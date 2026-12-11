# Compact profiles and password changes

Date: 2026-12-10 (Asia/Saigon). Status: implemented locally.

## Scope and execution record

User authorized redesigning the TenantAdmin, DepartmentAdmin and Employee profile forms to match the existing UI, reduce input size and add password changes. Investigation found that POST /api/me/password and the Auth service's password mutation already exist; the frontend previously lacked a shared connected form. The legacy Employee security branch only displayed a success toast.

Implementation uses shared profileStyles, OwnProfileForm and ChangePasswordForm. profileApi.changeOwnPassword explicitly allows only the two required password fields. TenantSettingsView uses the compact form without an extra oversized wrapper. OrganizationInformationForm now matches the same spacing/controls for DepartmentAdmin. ProfileView's legacy password stub uses the real component. Existing own-profile persistence, hidden JobTitle/Timezone values, self-scoped identity, organization access and Employee activity navigation remain.

Separate profile/password forms prevent profile saves from submitting passwords. Current/new/confirmation values live only in component memory. Password confirmation and UTF-8 byte limits are checked before submitting; the Auth service remains authoritative. Pending and completed guards prevent duplicate submissions; API failures retain values for correction, while success clears values and signs out through the existing auth client.

## Validation

- Focused frontend suite: 33 passing tests across ChangePasswordForm, ProfileForms, profileApi, TenantSettingsView, ProfileView.navigation and DepartmentAdminPortal.
- Covers API field allowlisting, Unicode byte bounds, confirmation, missing fields, duplicate pending submits, server failure messages, reveal controls, sign-out after success, sign-out failure reporting, preserved hidden profile values, existing role mounts/navigation and organization saving.
- Existing AuthService.UnitTests ChangePasswordTests: 7 passed, covering hash/session changes, wrong current password, missing password hash, failed-attempt limiting/reset, policy rejection and publication/outbox behavior.
- npm.cmd run lint passed. Production build to a temporary output directory passed with the existing large-chunk advisory.
- Isolated browser previews using the actual shared form/components and production CSS, with mocked profile/auth APIs: desktop 1280px and mobile 390px layouts for the three role compositions, including the retained DepartmentAdmin organization card. Password inputs measured 36px high; no horizontal overflow or browser page errors. Desktop and mobile screenshots were visually inspected. These previews do not test live role authorization or the complete portal shell.

No live account password or database was changed. Automated component/API adapter tests and existing backend unit tests do not constitute a live login/password-change end-to-end test. Deployment, commit/push, credentials/configuration and unrelated source changes are outside this task.
