# Implementation and validation record

Date: 2026-12-05 (Asia/Saigon). Authorization: the user's explicit acceptance of the own-profile and tenant/department information plan, excluding the removed profile attribute. The earlier clarification limits account editing to the signed-in account only. Implementation is local; deployment/live data modification is not implied.

## Delivered

- Shared self-profile editor for TenantAdmin, DepartmentAdmin and Employee: explicit first/last names, contact phone, job title, location and timezone. Email is read-only. The Employee form's local-only department selector and full-name splitting are removed from this save path.
- Existing GET/PUT /api/me retained. Validation includes phone syntax/length and timezone length/validity. Updates normalize strings/nulls, preserve identity/membership/authorization state and write a non-PII audit description atomically with the profile.
- Dedicated GET/PUT /api/tenant/information and /api/department/information. Controllers fix the organization type and accept only name/description; handlers resolve the live actor's organization and persisted role. Department lookup checks its tenant as well as its ID.
- OrganizationInformationForm provides initial load/retry, read-only code, editable name/description, disabled in-flight controls, error display and overview refresh. Tenant settings retain the separate existing download-policy control. Unsupported contact-email/seat-limit saves and their obsolete frontend helper/context mutation are removed.
- AuthContext refresh updates the current account's displayed name. Successful writes followed by refresh failures are reported as saved with a refresh problem, rather than as rejected writes.
- Audit events: UpdateOwnProfile and UpdateOrganizationInformation. Existing AuditLogs and entity columns are reused. No provider calls, scanning job, new dependency or schema change is introduced.

## Verification

Commands below were run from the relevant backend/frontend root. Build/test logs are in the local temporary directory with the `profile-org-` prefix, not committed.

| Check | Observed result |
| --- | --- |
| `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --no-restore --filter 'FullyQualifiedName~UpdateMe\|FullyQualifiedName~GetMe\|FullyQualifiedName~OrganizationInformation' --logger 'console;verbosity=quiet'` | 27 passed, 0 failed |
| Full backend unit suite, same project without filter | 1,158 passed, 7 skipped, 2 known pre-existing DisplayTimeTests failures |
| `npm.cmd run test -- src/features/profile src/features/department-admin/DepartmentAdminPortal.test.tsx` | Final focused run: 11 passed across 3 files |
| `npm.cmd run test` | Full run: 217 passed, 4 known pre-existing invitation failures across 39 files; this run preceded the final profile-refresh failure test addition, which passed in the focused run |
| `npm.cmd run lint` | Passed TypeScript checking after final frontend changes |
| `npm.cmd run build -- --outDir <task-specific temporary output directory>` | Passed; existing large-chunk warning remains. Tracked dist files were not changed |
| `dotnet build src/CleanArchCqrs.API/CleanArchCqrs.API.csproj --no-restore -c Release` | Passed, 0 errors, 15 compiler warnings |
| EF `migrations has-pending-model-changes` with AppDbContext, Release and --no-build | No model changes since the preceding removal migration |
| Backend/frontend `git diff --check` | Passed; line-ending notices only |

Coverage includes own-profile identity isolation, normalization and audit behavior; phone/timezone validation; tenant/department read-after-save; clearing description; unchanged codes/quota/authorization versions; unrelated tenant/department isolation; forbidden actor roles; revoked persisted roles despite stale claims; inactive accounts; mismatched department/tenant membership; frontend save/load failures and retries; no false success; updated shell identity; an API payload allowlist; and DepartmentAdmin settings navigation.

Known backend failures remain `DisplayTimeTests.FormatDateTime_FormatsWithVietnamTimeAndSuffix` and `DisplayTimeTests.FormatDate_ConvertsUtcToVietnamTime_CrossesMidnightCorrectly` (slash-versus-dash date formatting). Known frontend failures remain the two TenantManagementView.invitations tests and two TenantDepartmentDetailView.invitations tests seen before this implementation. Their behavior was not changed to make the unrelated tests pass.

## Operational limits and manual acceptance

The EF check used a dummy design-time connection; no user database was accessed or migrated. No live MySQL/Redis/browser acceptance was performed. Mock/InMemory tests do not establish deployment behavior. Existing pending migrations, including RemoveUserLanguage and the earlier storage work, still require the normal deployment process; this feature adds none.

In the configured test environment:

1. Sign in separately as Employee, TenantAdmin and DepartmentAdmin. Open their profile/settings entry, edit the six allowed fields, save, reopen and confirm persistence and header-name refresh. Clear optional values and try invalid/oversized phone/timezone input.
2. As TenantAdmin, update company name/description from Hồ sơ & Doanh nghiệp; verify the overview refreshes and code/quota/status do not change. Confirm the existing download-policy control still uses its separate endpoint.
3. As DepartmentAdmin, update department name/description from Hồ sơ & Phòng ban; confirm overview refresh, clearing description and immutable code/quota/membership. A manager awaiting setup must still be able to open personal profile settings.
4. Attempt organization APIs under Employee and the wrong admin role; expect 403. Confirm body fields such as tenantId, departmentId, code, quotas or roles cannot select/modify other records. Check audit entries without raw contact values.

No live cloud operation, user-database migration, secret/configuration edit, Git commit/push or deployment was performed. Prior unrelated work in both repositories was preserved.
