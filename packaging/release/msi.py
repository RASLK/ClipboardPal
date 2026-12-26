"""Check the MSI updater contract and pad the last sector of an unsigned WiX package."""

import struct
from uuid import UUID


MAGIC = bytes.fromhex("d0cf11e0a1b11ae1")
PACKAGE_CLSID = UUID("000c1084-0000-0000-c000-000000000046").bytes_le
MAX_PACKAGE_BYTES = 512 * 1024 * 1024
FREE = 0xFFFFFFFF
END = 0xFFFFFFFE
FAT_SECTOR = 0xFFFFFFFD
MINI_SECTOR_SIZE = 64
MINI_CUTOFF = 4096
DIRECTORY_ENTRY_SIZE = 128
MAX_METADATA_CHAIN_SECTORS = 16


def u32(data, offset):
    return struct.unpack_from("<I", data, offset)[0]


def stream_size(entry):
    return struct.unpack_from("<Q", entry, 120)[0]


def sector_count(length, size):
    return (length + size - 1) // size


def read_at(stream, offset, count):
    stream.seek(offset)
    data = stream.read(count)
    if len(data) != count:
        raise ValueError("Truncated MSI compound file metadata")
    return data


def read_msi_layout(stream, allow_partial):
    """Match the updater's size, CFB header, sector bounds and root storage checks."""
    length = stream.seek(0, 2)
    if not 512 <= length <= MAX_PACKAGE_BYTES:
        raise ValueError("MSI size is outside the updater's package bounds")
    header = read_at(stream, 0, 512)
    version, byte_order, shift = struct.unpack_from("<3H", header, 26)
    size = {(3, 9): 512, (4, 12): 4096}.get((version, shift))
    if not header.startswith(MAGIC) or byte_order != 0xFFFE or size is None:
        raise ValueError("Invalid MSI compound file header")
    if length % size and not allow_partial:
        raise ValueError("MSI length is not aligned to its sector size")
    sectors = sector_count(length, size) - 1
    fat_count, directory = struct.unpack_from("<2I", header, 44)
    first_fat = u32(header, 76)
    if not (0 < fat_count < sectors and directory < sectors and first_fat < sectors
            and directory != first_fat):
        raise ValueError("Invalid MSI FAT or directory sector bounds")
    root = read_at(stream, (directory + 1) * size, DIRECTORY_ENTRY_SIZE)
    if root[66] != 5 or root[80:96] != PACKAGE_CLSID:
        raise ValueError("Invalid Windows Installer root storage CLSID")
    return header, size, sectors, length


def claim_chain(fat, first, count, limit, used):
    """Claim exactly the declared sectors, rejecting cross-links, cycles and incomplete chains."""
    if count > limit:
        raise ValueError("MSI sector chain exceeds its bounds")
    chain = []
    for _ in range(count):
        if first >= limit or first in used:
            raise ValueError("Invalid, shared or cyclic MSI sector chain")
        used.add(first)
        chain.append(first)
        first = fat[first]
    if first != END:
        raise ValueError("MSI sector chain does not end at its declared size")
    return chain


def directory_streams(entries):
    """Find live streams in the flat directory emitted by WiX."""
    root, *children = entries
    if struct.unpack_from("<2I", root, 68) != (FREE, FREE) or any(entry[66] not in (0, 2) for entry in children):
        raise ValueError("Unsupported MSI directory layout for sector alignment")
    pending = [u32(root, 76)]
    seen = set()
    while pending:
        index = pending.pop()
        if index == FREE:
            continue
        if not 0 < index < len(entries) or index in seen or entries[index][66] != 2:
            raise ValueError("Invalid or cyclic MSI directory links")
        seen.add(index)
        entry = entries[index]
        if u32(entry, 76) != FREE:
            raise ValueError("MSI stream unexpectedly has a child entry")
        pending.extend(struct.unpack_from("<2I", entry, 68))
    if len(seen) != sum(entry[66] == 2 for entry in children):
        raise ValueError("MSI directory contains an unreachable stream")
    return (entries[index] for index in seen)


def padding_needed(stream, *, allow_partial=True):
    header, size, sectors, length = read_msi_layout(stream, allow_partial)
    tail_bytes = length % size
    if size == 512 and not tail_bytes:
        return 0
    fat_count = u32(header, 44)
    directory_count = u32(header, 40)
    mini_fat_count = u32(header, 64)
    difat = struct.unpack_from("<109I", header, 76)
    fat_ids = difat[:fat_count]
    if (size != 4096 or not 1 <= fat_count <= len(difat) or u32(header, 68) != END
            or u32(header, 72) != 0 or any(i != FREE for i in difat[fat_count:])
            or len(set(fat_ids)) != fat_count or header[8:24] != bytes(16) or header[34:40] != bytes(6)
            or struct.unpack_from("<H", header, 24)[0] != 0x3E
            or struct.unpack_from("<H", header, 32)[0] != 6 or u32(header, 56) != MINI_CUTOFF):
        raise ValueError("Unsupported MSI sector layout for alignment")
    if not 1 <= directory_count <= MAX_METADATA_CHAIN_SECTORS or mini_fat_count > MAX_METADATA_CHAIN_SECTORS:
        raise ValueError("Unsupported MSI directory or MiniFAT length for alignment")

    def read_sector(index):
        return read_at(stream, (index + 1) * size, size)

    last_sector = sectors - 1
    complete_sectors = sectors - bool(tail_bytes)
    if any(index >= complete_sectors for index in fat_ids):
        raise ValueError("MSI has an incomplete or out-of-range FAT sector")
    fat = struct.unpack(f"<{fat_count * size // 4}I", b"".join(map(read_sector, fat_ids)))
    if (len(fat) < sectors or any(fat[index] != FAT_SECTOR for index in fat_ids)
            or any(link != FREE for link in fat[sectors:])):
        raise ValueError("Invalid MSI FAT metadata")
    used = set(fat_ids)

    directory = claim_chain(fat, u32(header, 48), directory_count, sectors, used)
    entries = [data[offset:offset + DIRECTORY_ENTRY_SIZE]
               for data in map(read_sector, directory)
               for offset in range(0, size, DIRECTORY_ENTRY_SIZE)]
    root = entries[0]
    mini_size = stream_size(root)
    claim_chain(fat, u32(root, 116), sector_count(mini_size, size), complete_sectors, used)
    mini_fat_sectors = claim_chain(fat, u32(header, 60), mini_fat_count, complete_sectors, used)
    mini_fat = struct.unpack(f"<{mini_fat_count * size // 4}I", b"".join(map(read_sector, mini_fat_sectors)))
    mini_count = sector_count(mini_size, MINI_SECTOR_SIZE)
    if mini_size % MINI_SECTOR_SIZE or len(mini_fat) < mini_count:
        raise ValueError("Invalid MSI mini stream bounds")
    mini_used = set()

    tail_stream_end = False
    for entry in directory_streams(entries):
        name_length = struct.unpack_from("<H", entry, 64)[0]
        if (not 2 <= name_length <= 64 or name_length % 2
                or entry[name_length - 2:name_length] != b"\0\0"):
            raise ValueError("Invalid MSI stream name")
        name = entry[:name_length - 2].decode("utf-16le")
        if tail_bytes and name in ("\x05DigitalSignature", "\x05MsiDigitalSignatureEx"):
            raise ValueError("Only align MSI sectors before signing")
        first, length_bytes = u32(entry, 116), stream_size(entry)
        if length_bytes < MINI_CUTOFF:
            claim_chain(mini_fat, first, sector_count(length_bytes, MINI_SECTOR_SIZE), mini_count, mini_used)
        else:
            chain = claim_chain(fat, first, sector_count(length_bytes, size), sectors, used)
            if chain[-1] == last_sector:
                tail_stream_end = length_bytes % size == tail_bytes

    if (any(link != FREE and index not in used for index, link in enumerate(fat[:sectors]))
            or any(link != FREE and index not in mini_used for index, link in enumerate(mini_fat))):
        raise ValueError("MSI FAT contains unclaimed sectors")
    if tail_bytes and not tail_stream_end:
        raise ValueError("MSI EOF does not match the end of its final stream")
    return -length % size


def verify_msi_layout(stream):
    padding_needed(stream, allow_partial=False)


def align_msi(path):
    if path.suffix.casefold() != ".msi":
        raise ValueError("Expected a .msi file to align")
    with path.open("r+b") as stream:
        padding = padding_needed(stream)
        if padding:
            stream.seek(0, 2)
            stream.write(bytes(padding))
    return padding
