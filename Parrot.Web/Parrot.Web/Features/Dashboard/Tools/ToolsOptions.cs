namespace Parrot.Web.Features.Dashboard.Tools;

/// <summary>Turns the Tools page on (Tools__Enabled). Off, it says tool connections aren't available yet.</summary>
public sealed class ToolsOptions
{
    public const string SectionName = "Tools";

    public bool Enabled { get; set; }
}
