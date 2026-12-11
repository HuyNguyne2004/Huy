-- Read-only inventory. Set a tenant UUID; NULL intentionally selects no rows.
SET @tenant_id = NULL;

SELECT d.Id AS DepartmentId, d.QuotaBytes, d.SharedQuotaBytes, d.SharedUsedBytes,
       COALESCE(p.Granted,0) AS LedgerGranted, COALESCE(p.Allocated,0) AS LedgerAllocated,
       GREATEST(0,COALESCE(p.Granted,0)-COALESCE(p.Allocated,0)) AS AllocatableBytes,
       COALESCE(s.SharedGranted,0) AS LedgerSharedGranted,
       COALESCE(s.SharedUsed,0) AS LedgerSharedUsed
FROM Departments d
LEFT JOIN (SELECT OwnerId,SUM(GrantedBytes) Granted,SUM(AllocatedToChildrenBytes) Allocated
           FROM QuotaAllocations WHERE TenantId=@tenant_id AND OwnerKind=1 GROUP BY OwnerId) p ON p.OwnerId=d.Id
LEFT JOIN (SELECT OwnerId,SUM(GrantedBytes) SharedGranted,SUM(UsedBytes) SharedUsed
           FROM QuotaAllocations WHERE TenantId=@tenant_id AND OwnerKind=3 GROUP BY OwnerId) s ON s.OwnerId=d.Id
WHERE d.TenantId=@tenant_id;

-- Candidates only: unused shared quota can be intentionally allocated. Establish provenance before repair.
SELECT a.Id AS SharedAllocationId,a.OwnerId AS DepartmentId,a.StorageProviderId,a.RootAllocationId,
       a.ParentAllocationId,a.GrantedBytes,a.UsedBytes,a.Version,
       GREATEST(0,a.GrantedBytes-a.UsedBytes) AS MaximumPotentialReturn,
       p.AllocatedToChildrenBytes AS ParentAllocated,p.Version AS ParentVersion
FROM QuotaAllocations a JOIN QuotaAllocations p ON p.Id=a.ParentAllocationId
WHERE a.TenantId=@tenant_id AND a.OwnerKind=3;

-- These old terminal rows have ambiguous refund history. Never automatically refund them.
SELECT Id,UserId,QuotaUserId,ProviderId,QuotaAllocationId,Status,ReservedBytes,QuotaReservedBytes,
       ProviderReservedBytes,StorageCleanedAt
FROM FileUploadSessions WHERE TenantId=@tenant_id AND Status IN ('Failed','Expired') AND QuotaReleasedAt IS NULL;

SELECT Id,UserId,State,SizeBytes FROM QuotaReservations WHERE TenantId=@tenant_id;
SELECT Id,EntityId,DepartmentId,Action,Details,CreatedAt FROM AuditLogs
WHERE TenantId=@tenant_id AND (Action LIKE '%Offboard%' OR Action='EmployeeQuotaReclaimed') ORDER BY CreatedAt;
