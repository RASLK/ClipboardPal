"""Verify repository links, release instructions and the two synthetic UI demonstrations."""

from html import unescape
from pathlib import Path
import re
import unittest
from urllib.parse import unquote, urlsplit

ROOT = Path(__file__).resolve().parents[2]
DOCS = ROOT / "docs"


def headings(path):
    """Match the simple ATX headings used by the local guides."""
    anchors = set()
    for title in re.findall(r"^#+\s+(.+)$", path.read_text(encoding="utf-8"), flags=re.M):
        anchor = re.sub(r"[^\w -]", "", unescape(title.strip().lower())).replace(" ", "-")
        anchors.add(anchor)
    return anchors


class GuideTests(unittest.TestCase):
    def test_local_links_and_anchors(self):
        documents = [ROOT / "README.md", ROOT / "AGENTS.md", *DOCS.glob("*.md")]
        checked = 0
        for document in documents:
            text = document.read_text(encoding="utf-8")
            for link in re.findall(r"\[[^\]\n]*]\(([^\s)]+)\)", text):
                target = urlsplit(link)
                if target.scheme or target.netloc:
                    continue
                with self.subTest(document=document.name, link=link):
                    path = (document.parent / unquote(target.path)).resolve() if target.path else document
                    self.assertTrue(path.is_relative_to(ROOT))
                    self.assertTrue(path.exists())
                    if target.fragment and path.suffix == ".md":
                        self.assertIn(unquote(target.fragment), headings(path))
                checked += 1
        self.assertGreater(checked, 100)

    def test_six_guides_and_synthetic_demo_files(self):
        self.assertEqual({"ru", "de", "fr", "ja", "zh"},
                         {p.name.split(".")[1] for p in DOCS.glob("README.*.md")})
        for demo in ("panel-effects.gif", "capture-goals.ru.gif"):
            data = (DOCS / "screenshots" / demo).read_bytes()
            self.assertEqual(data[:6], b"GIF89a")
            self.assertTrue(data.endswith(b";"))
            self.assertGreaterEqual(data.count(b"\x21\xf9\x04"), 4)
            for guide in (ROOT / "README.md", DOCS / "README.ru.md"):
                self.assertIn(demo, guide.read_text(encoding="utf-8"))


if __name__ == "__main__":
    unittest.main()
