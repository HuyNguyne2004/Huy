# Own-profile context

The application already exposed GET/PUT /api/me, but the Employee form split a full name, omitted some stored fields and allowed a local-only department selection. Admin portals did not expose a shared profile editor.

The implemented contract is [SPEC.md](SPEC.md): explicit first/last names, phone, job title, location and timezone, editable by the signed-in account only. The same form is available to TenantAdmin, DepartmentAdmin and Employee. Membership and security fields are excluded. No avatar/security functionality is added by this change.

Backend entry points: MeController, UpdateMeCommand/Handler/Validator, GetMeQueryHandler, User.UpdateProfile. Frontend entry points: features/profile/OwnProfileForm.tsx and profileApi.ts, Employee ProfileView, TenantSettingsView and DepartmentAdminPortal settings.

Database: existing Users fields; no new schema migration beyond the preceding removal migration. Profile edits update UpdatedAt and append a metadata-only audit record, preserving AuthorizationVersion and cloud mappings.
