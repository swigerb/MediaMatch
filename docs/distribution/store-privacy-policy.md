# Media Match privacy policy draft

> **Draft for owner review, not a published policy.** Confirm these statements
> against the exact Store package, provider configurations and actual support
> practices before adopting and publishing them. The public policy URL and
> effective date are not yet established.

## Files and local data

Media Match accesses media files and folders you choose to scan, match and
rename. It reads names and metadata needed for those operations and can write
changes you explicitly apply. Rename history records paths and operations to
support undo; undo depends on the files and original paths remaining available.
Settings, history, provider caches and diagnostic logs can remain on the device.
They may contain filenames, paths, search terms or other information about your
library. Temporary thumbnails or diagnostic files may also be created.

On Windows, settings and undo data normally reside under
`%LOCALAPPDATA%\MediaMatch\`; other app data and temporary files may use
different locations. Uninstalling the app does not necessarily remove this
data. Review and remove retained app data yourself when no longer needed;
deleting history prevents its use for undo. Cache clearing is available in
settings. Back up files before deleting data or applying changes.

## Online services

When you use online matching, the app sends search terms such as titles and
other relevant identifiers to the selected metadata provider. Keyless TVMaze
and Wikidata requests also require a network connection; a keyless request is
not an offline request. Optional subtitle searches and downloads communicate
with their provider. Optional AI services can receive the prompt and relevant
context; an Ollama endpoint can be local or configured elsewhere. Providers
receive network information such as your IP address and handle requests under
their own terms and privacy policies. Do not include sensitive information in
searches or prompts you do not want sent to the selected service.

Online features and providers vary by configuration and may not be qualified
in every release. Local NFO/XML matching can operate without an online
provider. Microsoft processes Store installation, updates and related account
information under its own policies.

## Credentials and diagnostics

You may supply credentials for providers that require them. On Windows,
Media Match protects stored provider secrets using current-user Windows DPAPI;
other settings are not necessarily encrypted. Credentials are sent to the
service for which they are configured. Protect your Windows account and do not
share keys, settings files or unreviewed logs.

Diagnostic logs are stored locally and can include device or workflow details
and file paths. Review and redact diagnostics before sharing them for support.
Do not post personal data or credentials in the
[public issue tracker](https://github.com/swigerb/MediaMatch/issues).
This draft does not claim a retention period, telemetry practices or a
third-party disclosure policy beyond what the owner has verified.

## Contact and changes

The owner must confirm the support and privacy contact, effective date,
retention and deletion practices, and how changes to this policy will be
communicated before publishing a final policy. Do not use this draft's
repository URL as an approved Store privacy URL.
