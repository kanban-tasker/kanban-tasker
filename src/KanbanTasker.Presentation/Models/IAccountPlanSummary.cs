using System.ComponentModel;

namespace KanbanTasker.Presentation.Models;

/// <summary>Read-only account presentation shared with device settings.</summary>
public interface IAccountPlanSummary : INotifyPropertyChanged
{
    string CurrentAccountText { get; }
    string WorkspaceDataModeStatus { get; }
    bool ShowCommerce { get; }
    string PlanSummary { get; }
    bool IsCloudAccountResolving { get; }
    bool HasSignedInAccount { get; }
    string? AccountEmail { get; }
}
