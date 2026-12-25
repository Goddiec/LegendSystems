namespace LegendSystems.API.DBChanges
{
    public class changes
    {
        string one = $@"INSERT INTO tblapprovalrule
(
    RuleName,
    RequestType,
    Store,
    DepartmentCode,
    MinimumAmount,
    MaximumAmount,
    CurrencyCode,
    StepNo,
    StepName,
    ApproverType,
    ApproverUserId,
    ApproverRole,
    RequiredApprovals,
    IsActive,
    EffectiveFrom,
    EffectiveTo,
    CreatedAt,
    CreatedBy
)
VALUES
(
    'Supplier Payment Approval - Store 001',
    'SUPPLIER_PAYMENT',
    '001',
    NULL,
    0.00,
    1000000.00,
    'ZAR',
    1,
    'Admin Approval',
    'User',
    '021',
    NULL,
    1,
    1,
    CURDATE(),
    NULL,
    NOW(),
    'admin'
);";
    }
}
