# Employee offboarding: durable retries and email delivery

## Authorization and incident evidence — 2026-12-10

The user approved: “Execute the recommended fixes for the offboarding flow, keep the existing security and permission boundaries, add regression tests, and update the SDD.” Scope is employee offboarding; DepartmentAdmin and TenantAdmin HTTP entry points share this handler. Department-admin/tenant-admin offboarding commands are unchanged.

The supplied DMS log shows two executions: the first began at 19:13:31 Vietnam time, transferred two files into DepartmentShared, and finished at 19:13:49 after two SMTP cancellations; the next began at 19:13:54 and returned the already-disabled employee failure. The logs prove two executions, not a browser double-click or a gateway timeout. Current repository timeouts are 30 seconds in Axios and 60 seconds for the DMS gateway; neither proves the deployed first response timed out. LoggingBehavior previously called a returned Result.Failure “successfully handled,” which obscured this distinction.

## Current request/replay contract

- Both employee-offboarding controllers accept `Idempotency-Key` and pass it to OffboardEmployeeCommand. Nonblank keys up to 200 characters are accepted; only a SHA-256 key hash is stored. Existing callers without a key remain compatible but get a server-generated operation key, so those requests cannot replay by resubmission.
- EmployeeOffboardingOperations stores tenant, initiating actor, employee, payload hash, employee authorization version, original result JSON and SecurityEnqueuedAt. The unique index is `(TenantId, ActorUserId, KeyHash)`. Receipt lookup always explicitly scopes tenant and actor, even when query filters are bypassed.
- The authenticated caller must still be active and currently authorized: TenantAdmin/Admin within the tenant, or DepartmentAdmin within the employee's department. Existing Employee/recipient-role, tenant/department, self-handover and invitation validations remain. A receipt never grants another actor permission to retrieve the result.
- The same key and identical command payload return the exact original result, including original handover ID and timestamp, without creating another handover/grant/invitation intent, moving assets again or reclaiming quota again. Changed payload/employee returns `OFFBOARD_IDEMPOTENCY_CONFLICT` (HTTP 409). A new key for an inactive employee remains a failure; do not report success merely because someone is inactive.
- Reactivation or a subsequent employee authorization-version/department change prevents reuse of an old operation (`OFFBOARD_OPERATION_STATE_CHANGED`, HTTP 409). Reload committed employee state before replay: a competing request may have read an active employee just before discovering the first request's receipt.
- The mutation transaction takes ordered `SELECT ... FOR UPDATE` locks on caller and employee rows, rechecks live actor role/scope and employee activity, then rechecks the receipt. Same-employee operations serialize across API instances; a competing different key cannot transfer/reclaim twice. Locking the actor also serializes same-actor key reuse across different employees. UploadLifecycleFence is reused.
- A single-attempt EF execution strategy owns the transaction. Do not automatically rerun a tracked handover after an uncertain commit or external work. The durable receipt is the retry mechanism; physical best-effort moves run outside that delegate.

## Transaction and security boundaries

The account deactivation/version bump, upload-session cleanup, quota reclamation, logical handover, folder grant where applicable, audit, receipt, handover in-app notification and email intent commit together. A pre-commit failure rolls back the database changes. The existing failure-only storage journal/recovery remains; no post-mutation verification or periodic folder scanning is added.

After commit, existing coordinator calls still block/publish tenant and department authorization changes and enqueue identity provisioning. **SecurityEnqueuedAt means these required submissions were durably accepted, not that Redis/Auth projections have finished publishing.** A coordinator receipt may remain Pending; existing scopes remain fail-closed until their outboxes publish. No readiness or session bypass is introduced.

If required post-commit security submission fails, do not return successful completion. The committed receipt remains resumable with the same key. Replay retries the required coordinator operations with their stable existing hashes before marking SecurityEnqueuedAt; no core mutation repeats. Security exceptions retain their existing HTTP mapping (for example SecurityUnavailableException → 503, mutation pending/conflict → 409). A receipt with security submissions already recorded returns its original result after current caller/employee checks. The normal endpoint is still subject to authentication/security readiness middleware.

Handover recipient rights remain Viewer-only through the folder grant; manager custody uses existing department management authority. Preserve OwnerId, IsPendingHandover and DepartmentShared isolation. Sharing fixes and ZIP-only storage contracts remain unchanged.

## Durable notifications and email

NotificationQueue.Stage stages in-app records and optional EmailDeliveries in the caller transaction. SystemNotifier uses the same helper for its generic notifications, including quota notices, then attempts SignalR realtime delivery without SMTP. The offboarding handler stages its handover notice atomically and performs a best-effort realtime-only push after required security submissions. Existing in-app records survive push failures.

EmailDeliveryWorker handles pending intents in background scopes. Each item is claimed just before sending with a two-minute DB lease; SQL conditional updates prevent a second instance from claiming an active lease or a stale worker from overwriting its successor. Delivery has a 30-second cancellation budget, persisted attempt count, type-only failure code and exponential retry delay capped at one hour. Worker polling processes pending jobs, not folder structures. Delivered/suppressed jobs are not resent in normal operation; expired leases permit crash recovery. SMTP is **at-least-once**, since an SMTP acknowledgement can be lost after delivery; do not claim exactly-once email.

For InviteNewEmployee, the transaction stages an activation intent and an in-app-only handover notification. The worker obtains an EmployeeInvitation from Auth at delivery time, with a 48-hour lifetime starting at issuance. It never persists the raw token. Each attempt uses a fresh coordinated user version and provisioning outbox, avoiding duplicate identity-outbox version keys when SMTP fails. Current active account/tenant, unconfirmed email and Employee-only role eligibility are rechecked; accepted, disabled, moved-tenant or elevated/mixed-admin accounts do not receive an obsolete Employee invitation. The original creating/reactivating actor supplies trusted job provenance; required coordinator failures defer delivery. Missing/rejected intent recipients are suppressed, not continuously emailed.

Generic SystemNotifier callers now durably queue notification emails instead of awaiting SMTP. Specialized invitation/quota email services outside this offboarding path are not globally replaced. No fire-and-forget task captures a request-scoped DbContext.

## Frontend and result logging

DepartmentAdmin OffboardEmployeeModal has a synchronous in-flight ref in addition to its disabled button. It retains one explicit key for the same department/employee/payload after an ambiguous network/security error; editing the payload creates a new key. The key is passed by departmentApi as an HTTP header, never as a command-body field. Success switches to the result view; it cannot submit again while that result is shown. The ref survives normal modal close/reopen while mounted, but is not browser-persistent across page reloads. Do not interpret a later inactive-account error with a different key as proof of success for a different request.

LoggingBehavior logs returned Result failures as business failures at Warning level and logs true successes separately. It does not log request payloads or private failure text.

## Changed components / action record

- Domain: EmployeeOffboardingOperation and EmailDelivery.
- Application: NotificationQueue, offboarding command/handler, IApplicationDbContext, ISystemNotifier realtime-only publishing contract, LoggingBehavior.
- Infrastructure: model/configuration, SystemNotifier, EmailDeliveryWorker registration and migration `20261210123653_AddOffboardingReceiptsAndEmailDelivery`.
- API: DepartmentEmployeesController and TenantUsersController header forwarding/conflict mapping.
- Separate frontend repository: OffboardEmployeeModal.tsx, departmentApi.ts, replay/API regression tests and updated existing offboarding contract probe after the pulled drive-module relocation.
- Four existing integration-test alert-monitor stubs lacked the recently added OneDrive auth-notification method. Their no-op methods were completed solely to compile the regression project; no OneDrive production behavior changed.

## Verification and delivery

- Focused backend: **97 passed**, covering employee offboarding/replay, notification persistence, delivery retry/lease behavior, activation eligibility/token non-persistence, business-result logging, handover file/folder sharing and quota locks.
- Frontend: **6 passed** (duplicate submissions, stable/changed keys, HTTP header/error propagation, quota display). `node tests/offboarding-contracts.mjs` passes custody/colleague/invitation/invalid-recipient and shared-folder API probes. TypeScript and production build pass; build output was placed in a temporary directory to preserve the tracked dist files from the pull.
- Migration scaffolding and model comparison pass; offline incremental SQL contains only the two new tables and their indexes. No live database was contacted or migrated.
- Real MySQL tests were added for same/different-key concurrency, rollback after account revocation and competing email-worker leases. The integration project compiles. **Execution is unavailable locally because the Docker Linux engine pipe is absent.** EF InMemory tests are not proof of real MySQL locking/rollback.
- Full unit-suite result: **1,428 total; 1,414 passed, 7 failed, 7 skipped**. Failures are in untouched department-admin creation/self-setup and date-format tests: creation fixtures omit the currently required storage provider; date tests expect slash separators while actual output uses dashes. These flows were not changed to make the unrelated tests pass.
- Real VPS HTTP, Redis/Auth publication, SMTP and Google Drive behavior remain deployment verification. No commit, push or deployment was performed.

Apply the new migration before starting updated API workers, then deploy backend and frontend together. Verify the same key returns the original result, a different payload with that key gets 409, and notification emails are delivered/retried by the worker. Do not delete completed receipts casually: their hashes/result are the durable replay contract. No historical offboarding receipt is fabricated; older disabled accounts remain subject to the existing inactive-account rejection.

Focused backend command (97 passing):

```powershell
dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --no-restore --filter 'FullyQualifiedName~OffboardEmployeeCommandHandlerTests|FullyQualifiedName~SystemNotifierTests|FullyQualifiedName~EmailDeliveryWorkerTests|FullyQualifiedName~LoggingBehaviorResultTests|FullyQualifiedName~HandoverFileSharingTests|FullyQualifiedName~DepartmentSharedFolderSharingTests|FullyQualifiedName~QuotaLockMonitorTests'
```

Frontend commands, from Cloud-DMS-FE:

```powershell
npm.cmd test -- src/features/department-admin/components/OffboardEmployeeModal.replay.test.tsx src/features/department-admin/components/OffboardEmployeeModal.quota.test.tsx src/features/department-admin/api/departmentApi.offboarding.test.ts
node tests/offboarding-contracts.mjs
npm.cmd run lint
```

MySQL concurrency command, only when the local Docker engine is available (the existing fixture creates an isolated disposable MySQL container):

```powershell
dotnet test tests/CloudDms.IntegrationTests/CloudDms.IntegrationTests.csproj --no-restore --filter 'FullyQualifiedName~OffboardingReplayIntegrationTests'
```
