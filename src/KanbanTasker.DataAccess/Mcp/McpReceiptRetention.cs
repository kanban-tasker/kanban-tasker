namespace KanbanTasker.DataAccess.Mcp;

internal static class McpReceiptRetention
{
    // Retain retry evidence beyond the supported ten-minute credential lifetime,
    // including validation clock skew and timestamp rounding. This storage floor
    // remains fixed when an individual host uses a shorter access-token setting.
    public const int TokenSafetyMarginSeconds = 11 * 60;
}
