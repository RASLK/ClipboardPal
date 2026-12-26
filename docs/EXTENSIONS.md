# Optional ClipboardPal extensions

## Manual exchange

The [exchange window](../src/ClipboardPal.App/ClipExchangeWindow.axaml.cs) transfers one reviewed text or OCR result. The user chooses each transfer and destination independently. The [format](../src/ClipboardPal.Core/Services/ClipExchange.cs) carries a version, a fresh transfer ID, a UTC creation time and up to 64 KiB of valid UTF-8. Blank input, malformed Unicode and embedded NUL are rejected. The password-protected envelope carries no source application, device identifier, image or list membership. A password is needed even on the local network.

| Route | Authorization and limits | Failure behavior |
| --- | --- | --- |
| Local file | A system picker supplies a fully qualified `.clipshare` path. Only encrypted bytes are staged in the destination directory. | The atomic move refuses to replace an existing file. Cancelled or late picker results have no authority to write. |
| [LAN](../src/ClipboardPal.Core/Services/LanExchange.cs) | A two-minute offer listens on a selected private IPv4 interface. The recipient checks the TLS certificate fingerprint from the invitation. The sender reviews the peer address before releasing ciphertext. | Timeout, refusal and window closure end the offer. Acknowledgment indicates receipt of the encrypted message. Only the recipient can import it. |
| [WebDAV](../src/ClipboardPal.Core/Services/WebDavExchange.cs) | Use an existing HTTPS collection, optionally with separate Basic credentials. The client creates a random 32-hex filename with the `.clipshare` suffix. PUT sends [If-None-Match: *](https://www.rfc-editor.org/rfc/rfc9110.html#section-13.1.2) and requires 201. GET requires 200. | The combined header and body deadline is 30 seconds. [Automatic redirects](https://learn.microsoft.com/en-us/dotnet/api/system.net.http.httpclienthandler.allowautoredirect?view=net-10.0) and cookies are disabled. Rejected credentials can be corrected. An uncertain PUT leaves a code for manual verification and ends that attempt. Delete the object on the server when finished. |

Send invitation and password separately. Copying an invitation is explicit and uses the clipboard watcher. Anyone with access to the operating system clipboard may read a copied code. A server or LAN peer can observe timing, addresses and message sizes. ClipboardPal starts no discovery service, background synchronization or periodic upload. Expiration controls import and cannot revoke a file already given to someone else.

The [importer](../src/ClipboardPal.Core/ViewModels/MainViewModel.Exchange.cs) rechecks seven-day expiry, clock drift, pause and capacity. It compares exact text against history and Trash, generates a local ID and waits for persistence. It never pastes or requests a link preview. Cancelling a password prompt allows a retry with the same encrypted bytes or a change of source.

## Future integrations

The proposals below remain separate from manual text exchange. The local clipboard, panel and capture editor must continue to work offline. Any future persistent index or device enrollment needs its own retention, recovery and removal tests.

| Scenario | Minimal useful result | Failure and cancellation | Evidence before release |
| --- | --- | --- | --- |
| Drop a local file | Keep a reference after an explicit drop. Show the file name, type and availability. Open or copy the path only on request. | A moved or unmounted file remains unavailable. Do not follow a replacement silently. Forgetting the reference never deletes the file. | Same name on different volumes, removable media, aliases, a missing target, directories and mixed selections. Verify no file content enters backup or the search index. |
| Browser selection | An explicit action previews selected text and an optional sanitized source label. The user confirms the fields to send. | The browser owns access to the active selection. Closing the page invalidates the request. Private browsing is excluded by default. | Cancelled request, closed tab, navigation before confirmation, very large selection, duplicate delivery, denied access. Confirm no cookies, form contents or browsing history are sent. |
| IDE selection | Send a selected code fragment with an optional language hint for a local template or comparison. | No workspace scan. Do not include an absolute path, remote or project metadata. Reject stale or oversized inputs before persisting a draft. | Two editors with different focus, a selection changed during confirmation, Unicode identifiers, empty and multi-cursor selections. Verify no execution or unsolicited paste. |
| Local assistance | Offer an optional local model for a user-selected text or OCR draft. Show changes in a second pane and require explicit acceptance. | No cloud fallback. Cancel and stop the process on timeout, profile change, memory pressure or shutdown. Unavailable models leave the original draft editable. | Offline operation, denied model access, over-budget input, cancellation during generation, untrusted instruction-like text and a check for residual processes. Measure latency and peak memory on each supported architecture. |
| Semantic search | Build a separate, rebuildable local index only with consent. Display why a result matched. Exact search stays available during rebuild. | Apply pause, exclusions, deletion and retention to the index. Check current eligibility again before returning each card. Reset removes the index and pending jobs. | Delete and restore during indexing, changed privacy rules, interruption, a model update, multiple languages and rebuilding from a cold profile. Measure size, recall and false positives against synthetic queries. |
| Mobile companion | Begin with a foreground share target and an inbox. The user selects a device and item, previews it and accepts it on the destination. | No background clipboard monitoring. Denied permissions, offline devices or expired transfers must leave the local original intact. | Two-device handoff, network loss and reconnection, offline cancellation, duplicate receipt, revocation, lock and an expired share. |

## Contracts and boundaries

- Desktop adapters own file pickers, permission prompts and external transports. Core validates bounded requests and applies the same privacy policy used for local capture. Neither a CLI command nor an extension may silently write or paste clipboard contents.
- Keep the existing desktop activation channel limited to its fixed commands and status codes. Use a separate, versioned protocol for content, with an explicit identity, a request ID, a content type, a size limit and an expiry. Reject unknown versions and capabilities before reading the body. Return predefined results without echoing private data.
- Prefer an out-of-process adapter over in-process plugins. Grant only the requested operations for a specific destination. Dropping the connection cancels work that has not been committed. A receipt records an accepted action once. Repeating an acknowledged request must not duplicate it.
- Timings, counts and failure categories suffice for local diagnostics. A new component needs uninstall, storage cleanup and disabled-by-default tests before it can join startup.

## Device sync design gate

1. **Enrollment.** Use explicit pairing with visible device names, user confirmation on both sides and revocation from either side. Require a reviewed, established end-to-end encryption implementation and platform key storage. Define recovery and loss-of-device behavior before choosing a service. Do not reuse the unencrypted history backup as a transport.
2. **Scope.** Start with individual, manually shared clips. Treat new captures, history, OCR, templates, search rules, application names and file paths as private by default. Offer history synchronization separately with its own retention and cost estimate.
3. **Delivery.** Keep an outbound record per item and destination. Retry transient errors with backoff and an expiry. Deduplicate by stable revision and destination. Acknowledgment follows durable storage on the recipient. Do not replay a paste.
4. **Conflict and deletion.** Preserve both versions of concurrent text edits until resolution. A delete marker must suppress older offline edits during reconnect. Keep deletion markers through the maximum supported offline interval. Require a fresh baseline beyond that interval. Explain that revocation stops future access and cannot remove independently exported copies.
5. **Verification.** Use synthetic devices, a controllable clock and a transport simulator. Test reordered delivery, duplicate acknowledgments, interrupted image transfer, deletion before arrival, clock skew, a full disk and device removal while offline. Verify exact content on both sides after restart. A disabled device must make no background connection.

## Decisions that would change the product

Before adding background synchronization, agree on the hosting model, supported mobile platforms, device limits, maximum offline interval, retention and recovery experience. For local models, decide the permitted model licenses, download size, per-device memory limit and which languages meet the quality bar. Keep each experiment removable until these decisions and platform checks are complete.
