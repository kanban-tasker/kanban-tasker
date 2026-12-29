namespace KanbanTasker.Shared.Models
{
    public sealed class AppUserSettings
    {
        public string DefaultView { get; set; } = "Home";
        public string DefaultDueTime { get; set; } = "17:00";
        public bool EnableDueNotifications { get; set; } = true;
        public bool UseColumnColors { get; set; }
        public bool CompactCompletedCards { get; set; } = true;
        public bool OpenCalendarFullScreen { get; set; }
        public bool ShowAgendaAcrossWorkspaces { get; set; }
        public double DefaultColumnWidth { get; set; } = 260;
        public bool RestoreWindowPlacement { get; set; } = true;
        public string StartDateColumnMatch { get; set; } = "In Progress";
        public string FinishDateColumnMatch { get; set; } = "Closed,Complete,Completed,Done";
        public string DefaultRecurrenceBehavior { get; set; } = "RegenerateOnComplete";
    }
}
