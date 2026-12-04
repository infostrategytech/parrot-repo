namespace Parrot.SharedComponents.DesignSystem.Mobile;

/// <summary>One thing the + adds (Photos, Camera, Files, a link): its name, its icon, and what it does.</summary>
public sealed record MobileComposerTool(string Label, IconName Icon, Func<Task> Pick);
