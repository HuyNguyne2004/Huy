# Own-profile editing

Date: 2026-12-05 (Asia/Saigon). Status: implemented locally. The user approved the read/update plan and specified **own profile only**, with the account language attribute excluded. No account-management permission is granted by this feature.

## Contract

TenantAdmin, DepartmentAdmin and Employee accounts can read and edit their own display/contact information. Since 2026-12-09 the common UI hides JobTitle and Timezone for all roles; their existing API fields, validation and persisted values remain supported. Existing authenticated self-profile access for other roles is preserved. The user ID comes from ICurrentUserService; the request contains no target ID.

| Stored field | Rule |
| --- | --- |
| FirstName | Required, trimmed, maximum 100 characters |
| LastName | Required, trimmed, maximum 100 characters |
| PhoneNumber | Optional; maximum 25 characters; digits, international plus sign, spaces, parentheses, dots and hyphens |
| JobTitle | Optional, maximum 100 characters |
| Location | Optional, maximum 100 characters |
| Timezone | Optional, maximum 64 characters; valid IANA/Windows ID supported by the server |

Optional blank fields are normalized to null. Name fields remain explicit; the frontend does not split a full-name string. FullName is derived from the two names. Timezone is a stored preference; this change does not introduce application-wide date conversion behavior.

Email, password, roles, account status, tenant/department membership, quota, IDs, confirmation/provisioning/security state and timestamps are not accepted editable fields. UpdatedAt is maintained by the server. A profile edit does not bump AuthorizationVersion, revoke sessions, change Redis permissions, move folders or call a cloud provider.

## API and execution

- GET /api/me: existing authenticated endpoint, returns MeDto with current profile fields.
- PUT /api/me: existing endpoint, accepts the six fields above. Success is HTTP 204. Malformed/invalid input returns HTTP 400 through existing model/FluentValidation handling. Authentication remains required.
- UpdateMeCommandHandler loads only the current active user, normalizes the allowed values, updates the profile and saves an UpdateOwnProfile audit event in the same SaveChanges. Audit details do not contain raw phone/name/location values. User.AuthorizationVersion remains the existing concurrency token; this task introduces no new revision column.
- Sensitive identity changes continue to use their dedicated flows. Extra JSON keys do not become entity assignments.

## Frontend

OwnProfileForm is shared across the Employee profile information tab, TenantAdmin settings and DepartmentAdmin settings. It loads GET /me, shows email read-only, exposes FirstName/LastName/PhoneNumber/Location (labelled “Địa chỉ”), disables the form while saving and displays API errors without claiming success. Load failures offer retry. A successful PUT is followed by GET /me and AuthContext.updateUser, refreshing the shell name and Employee profile header. A failed refresh is distinguished from a failed save.

TenantAdmin navigation: **Hồ sơ & Doanh nghiệp**. DepartmentAdmin navigation: **Hồ sơ & Phòng ban**. DepartmentAdmins awaiting initial department setup can still open their personal profile; their organization form appears after membership exists. Department membership cannot be changed from the profile form.

Avatar and 2FA controls are outside this implementation's acceptance scope. Password changes now use the separate authenticated flow described below, rather than PUT /me. Earlier draft avatar requirements are not evidence of a persistent avatar API. The common personal-information form does not upload files.

## Schema and related contracts

This implementation uses existing columns and needs no additional migration. The preceding RemoveUserLanguage migration remains required wherever it has not yet been applied; historical migrations remain immutable. See [organization information](../organization-information/SPEC.md) for tenant/department editing and its implementation/validation record.

## Authorization record

The user explicitly instructed: “I accept the plan. Execute the features for editing own profile and tenant/department information, excluding language, and update the SDD.” Local source/tests/docs are authorized. No database update, live cloud operation, credential/configuration edit, commit, push or deployment is included.

## Profile and activity UI simplification — 2026-12-09

User explicitly authorized removing IP columns and simplifying personal profiles for all roles, removing TenantAdmin company information, and updating SDD, while retaining the virus-related control. OwnProfileForm now exposes only Họ, Tên, Số điện thoại and Địa chỉ, with email read-only. Location remains the stored/API field name, with the existing 100-character limit. JobTitle/Timezone are hidden inputs, not deleted columns: the form retains their loaded values in the current PUT /me payload so saving another field does not clear them. This does not create a new SystemAdmin settings/profile page. TenantAdmin no longer mounts the company-information form; DepartmentAdmin organization editing remains. See [organization-information UI changes](../organization-information/SPEC.md) and [execution record](UI-SIMPLIFICATION.md).

## Employee profile navigation — 2026-12-10

User requested removing the four in-page Employee profile buttons: Thông tin cá nhân, Bộ nhớ & Dung lượng Drive, Bảo mật & Đăng nhập, and Nhật ký hoạt động. ProfileView now uses the parent-selected initialTab directly, without its own tab buttons/local navigation state. Hồ sơ & Cài đặt continues to show OwnProfileForm. Existing sidebar activity navigation still selects activity content, and the separate sidebar storage screen remains. No backend account, security or audit behavior changed. Verification: frontend type checking and production build to temporary output passed.

## Employee activity moved inside settings — 2026-12-10

The user clarified that Nhật ký hoạt động should be a tab inside Hồ sơ & Cài đặt and removed from the Employee navbar/sidebar. This supersedes the earlier all-profile-buttons removal only for this navigation. Employee/User settings now has two controlled tabs: Hồ sơ cá nhân and Nhật ký hoạt động. UserPortal owns the selected tab and passes its change callback to ProfileView. The employee-only audit sidebar entry, employee audit header mapping and separate UserPortal audit-navigation branch were removed. Storage/security tab buttons are not restored; the separate storage navigation remains. SystemAdmin/TenantAdmin/DepartmentAdmin audit navigation and all backend audit behavior are unchanged.

Verification: npm.cmd run lint passed; ProfileView.navigation, ProfileForms and QuotaUiEnhancements tests passed (18 tests); production build to "$env:TEMP/employee-activity-tab-build" passed with the existing chunk advisory. Tests exercise Employee/User sidebar removal and settings navigation, two-way inner-tab switching and retained profile editing. No database, backend source, commit or deployment change was performed.

## Compact profile and password changes — 2026-12-10

User requested redesigning Hồ sơ for TenantAdmin, DepartmentAdmin and Employee to match the existing UI with smaller inputs and a working password-change feature. OwnProfileForm now uses compact white cards, blue icon accents and pill buttons. The shared styles cap cards at max-w-3xl and field groups at max-w-2xl; single-line inputs are 36px high. Name/contact fields use two columns on wider screens and one on mobile. Email remains read-only. DepartmentAdmin's retained organization form uses the same presentation, with a short resizable description field. TenantAdmin's removed company-information panel stays removed. Employee's profile/activity tabs remain.

ChangePasswordForm is a separate card below personal information. It collects current password, new password and confirmation, with accessible show/hide buttons, pending-submit protection and truthful error states. It replaces the old Employee security branch's toast-only password form as well. No new security navigation tab is introduced.

- POST /api/me/password already exists. The client sends only currentPassword and newPassword; confirmation and target user IDs are never sent. MeController derives the identity from the authenticated user. Success returns HTTP 204.
- Validate nonempty fields, exact confirmation equality and the existing Auth service's 12–72 **UTF-8 byte** new-password policy. Do not trim passwords or replace this with a character count/composition policy.
- The Auth service verifies the current hash, applies its existing failed-attempt limits, changes the hash, increments SessionGeneration and publishes the updated security state through its existing outbox/recovery flow. Redis/Auth service availability remains a dependency. Google-only accounts without a password receive identity_no_password; this UI does not provision their first password.
- On successful change, clear the three password values and call AuthContext.logout to clear local and cross-tab authentication and return to login. Existing sessions are invalidated by Auth. Rejected changes never claim success or log out. If local sign-out itself fails after success, explain that the password changed and request manual sign-out instead of claiming the change failed.
- Map password_mismatch, password_policy, identity_no_password and authentication_failed to user-facing Vietnamese messages; unknown failures use a generic message without exposing internal errors. Do not persist or log passwords.

No backend source, password policy, schema, migration, scanning policy or role boundary was changed. See [implementation and validation](COMPACT-PROFILE-PASSWORD.md).

## Vietnamese name-field presentation — 2026-12-10

User requested the project-specific convention **firstName = Họ** and **lastName = Tên đệm và tên** on frontend name creation/editing forms. For example, Nguyễn Văn An is entered as firstName "Nguyễn" and lastName "Văn An"; existing FullName concatenation remains firstName followed by lastName. Do not substitute conventional English given-name/family-name ordering for this explicit product convention.

Applied to OwnProfileForm (all existing role mounts), SystemAdmin EditUser/CreateTenant/AssignTenantAdmin/ReplacePendingTenantAdmin/OffboardTenantAdmin forms, DepartmentAdmin AddMember/OffboardEmployee forms, and TenantAdmin OffboardDepartmentAdmin/ReplacePendingDepartmentLead forms. Several legacy forms displayed family-name labels on lastName-bound inputs; their input value/change bindings were aligned with the new labels so form submission matches the displayed meaning. Placeholders and CreateTenant's missing-field messages follow the same convention. Existing JSON keys, backend entities and validation are unchanged; existing stored names are not swapped or migrated.

The existing CreateDepartmentUserView full-name input retains its "Họ và tên nhân sự" label. Its split now sends the first whitespace-delimited segment as firstName and remaining segments as lastName, matching displayed FullName order. This convenience split cannot infer compound surnames; explicit two-part forms accept user-entered parts. The existing single-segment fallback is retained. No new name-normalization or database migration policy is introduced.

Action record: audited frontend references to name fields, corrected the ten two-part forms plus the full-name submission mapping, and checked that obsolete English/reversed labels are absent. Verification: 20 tests passed across VietnameseNameFields, ProfileForms, OffboardEmployeeModal.quota and TenantManagementView.invitations. New behavior tests exercise employee creation and existing-account editing payloads plus full-name department-lead creation; profile role tests verify both loaded fields under the correct labels. Type checking and production build passed, with the existing large-chunk advisory. No live account, backend/schema, commit or deployment change.
