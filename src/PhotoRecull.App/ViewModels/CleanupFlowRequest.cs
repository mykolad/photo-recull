using PhotoRecull.Core.Settings;

namespace PhotoRecull.App.ViewModels;

// UseTakeout: a new cleanup starts by choosing a Google Takeout export, not in the browser.
public sealed record CleanupFlowRequest(Guid? ExistingCleanupId, IReadOnlyList<TargetSettings> Targets, bool UseTakeout = false);
