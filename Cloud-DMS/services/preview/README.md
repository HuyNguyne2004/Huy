# Preview service retired

The online document viewer and converter are removed under the ZIP-only storage policy. Do not deploy a preview container or configure Preview settings.

Historical FilePreviewArtifact rows and deletion/accounting routines remain for existing data; this refactor does not rewrite or delete cloud objects.

See [.sdd storage policy](../../.sdd/features/files/storage-policy/SPEC.md) and [execution record](../../.sdd/features/files/storage-policy/EXECUTION.md).
