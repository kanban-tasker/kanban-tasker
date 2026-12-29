namespace KanbanTasker.Api.Auth;

/// <summary>Opt-in for the mapped read-only browser-session bootstrap GET.</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
internal sealed class BrowserSessionBootstrapAttribute : Attribute;
