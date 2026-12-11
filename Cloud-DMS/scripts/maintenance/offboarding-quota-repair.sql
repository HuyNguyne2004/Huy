-- REVIEWED, TARGETED historical grant repair. Never run against unidentified excess quota.
-- All parameters are fail-closed. Fill them from a reviewed inventory, with uploads/allocation changes paused.
-- The script ends in ROLLBACK. Review row counts and proposed counters before an explicitly approved COMMIT.
-- This does NOT repair ambiguous historical upload refunds or physical storage counters.
SET @tenant_id=NULL, @shared_allocation_id=NULL, @repair_id=NULL, @actor_id=NULL;
SET @return_bytes=0, @expected_granted=NULL, @expected_used=NULL, @expected_version=NULL;

START TRANSACTION;
SELECT a.Id,a.GrantedBytes,a.UsedBytes,a.Version,p.Id AS ParentId,p.AllocatedToChildrenBytes
FROM QuotaAllocations a JOIN QuotaAllocations p ON p.Id=a.ParentAllocationId
WHERE a.Id=@shared_allocation_id AND a.TenantId=@tenant_id FOR UPDATE;

UPDATE QuotaAllocations a JOIN QuotaAllocations p ON p.Id=a.ParentAllocationId
SET a.GrantedBytes=a.GrantedBytes-@return_bytes,a.Version=a.Version+1,
    p.AllocatedToChildrenBytes=p.AllocatedToChildrenBytes-@return_bytes,p.Version=p.Version+1
WHERE a.Id=@shared_allocation_id AND a.TenantId=@tenant_id AND a.OwnerKind=3
  AND p.TenantId=a.TenantId AND p.OwnerKind=1 AND p.OwnerId=a.OwnerId
  AND a.GrantedBytes=@expected_granted AND a.UsedBytes=@expected_used AND a.Version=@expected_version
  AND @return_bytes>0 AND a.GrantedBytes-a.UsedBytes>=@return_bytes
  AND a.AllocatedToChildrenBytes=0 AND p.AllocatedToChildrenBytes>=@return_bytes
  AND @repair_id IS NOT NULL AND EXISTS(SELECT 1 FROM Users u WHERE u.Id=@actor_id AND u.IsActive=1)
  AND NOT EXISTS(SELECT 1 FROM AuditLogs log WHERE log.Id=@repair_id);
SET @changed=ROW_COUNT();

-- A successful multi-table update affects exactly two allocation rows.
UPDATE Departments d SET d.SharedQuotaBytes=(SELECT COALESCE(SUM(a.GrantedBytes),0) FROM QuotaAllocations a
    WHERE a.TenantId=@tenant_id AND a.OwnerKind=3 AND a.OwnerId=d.Id)
WHERE @changed=2 AND d.TenantId=@tenant_id AND d.Id=(SELECT OwnerId FROM QuotaAllocations WHERE Id=@shared_allocation_id);
INSERT INTO AuditLogs(Id,TenantId,DepartmentId,UserId,Action,EntityName,EntityId,Details,CreatedAt)
SELECT @repair_id,@tenant_id,OwnerId,@actor_id,'OffboardingQuotaRepair','QuotaAllocation',Id,
       JSON_OBJECT('ReturnedBytes',@return_bytes,'PreviousGranted',@expected_granted,'PreviousUsed',@expected_used),UTC_TIMESTAMP(6)
FROM QuotaAllocations WHERE Id=@shared_allocation_id AND @changed=2;
SELECT @changed AS AllocationRowsChanged, a.Id,a.GrantedBytes,a.UsedBytes,p.GrantedBytes-p.AllocatedToChildrenBytes AS AllocatableOnProvider
FROM QuotaAllocations a JOIN QuotaAllocations p ON p.Id=a.ParentAllocationId WHERE a.Id=@shared_allocation_id;
ROLLBACK;
