namespace KanbanTasker.Shared.Services
{
    public interface IDatabaseServices
    {
        void BackupDB(string destPath);
    }
}