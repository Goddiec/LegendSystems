namespace LegendSystems.API.Authentication;

// Apply only after verifying the action's database resolver, store checks and audit behavior.
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
internal sealed class CompanyOperationAttribute(string method, string permission, params string[] queryKeys) : Attribute
{
    internal string Method { get; } = method;
    internal string Permission { get; } = permission;
    internal string[] QueryKeys { get; } = queryKeys;
    public string? StoreQuery { get; set; }
    public bool AllowOmittedStore { get; set; }
    public int MaxBodyBytes { get; set; }
}
