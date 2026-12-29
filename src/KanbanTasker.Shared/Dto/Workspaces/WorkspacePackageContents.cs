using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;

namespace KanbanTasker.Shared.Dto;

public static class WorkspacePackageContents
{
    private static readonly UTF8Encoding SpreadsheetEncoding = new(encoderShouldEmitUTF8Identifier: true);

    public static async Task WriteGuideAndTablesAsync(
        ZipArchive archive,
        WorkspaceImportRequestDto workspace,
        CancellationToken cancellationToken)
    {
        var boards = workspace.Boards.ToDictionary(board => board.Id, board => board.Name);
        var lists = workspace.Lists.ToDictionary(list => list.Id, list => list.Name);
        var tasks = workspace.Tasks.ToDictionary(task => task.Id, task => task.Title);
        await WriteGuideAsync(archive, workspace, cancellationToken);
        await WriteTableAsync(archive, "Tasks.csv",
            ["Task ID", "Board", "Column", "Title", "Description", "Start", "Due", "End", "Archived", "Repeats", "Tags"],
            workspace.Tasks.Select(task => new[]
            {
                Number(task.Id), boards.GetValueOrDefault(task.BoardId, ""), task.Category, task.Title, task.Description,
                Date(task.StartAt, task.StartDate), Date(task.DueAt, task.DueDate), Date(task.EndAt),
                task.IsArchived || task.ArchivedAt.HasValue ? "Yes" : "No", task.RecurrenceKind, task.Tags
            }), cancellationToken);
        await WriteTableAsync(archive, "Steps.csv",
            ["Task ID", "Task", "Step", "Complete", "Order"],
            workspace.Steps.Select(step => new[]
            {
                Number(step.TaskId), tasks.GetValueOrDefault(step.TaskId, ""), step.Title,
                step.IsComplete ? "Yes" : "No", Number(step.Position)
            }), cancellationToken);
        await WriteTableAsync(archive, "Lists.csv",
            ["List ID", "Name", "Notes", "Archived"],
            workspace.Lists.Select(list => new[]
            {
                Number(list.Id), list.Name, list.Notes, list.ArchivedAt.HasValue ? "Yes" : "No"
            }), cancellationToken);
        await WriteTableAsync(archive, "List items.csv",
            ["List ID", "List", "Title", "Notes", "Complete", "Due", "Archived", "Repeats", "Tags"],
            workspace.ListItems.Select(item => new[]
            {
                Number(item.ListId), lists.GetValueOrDefault(item.ListId, ""), item.Title, item.Notes,
                item.IsCompleted ? "Yes" : "No", Date(item.DueAt),
                item.ArchivedAt.HasValue ? "Yes" : "No", item.RecurrenceKind, item.Tags
            }), cancellationToken);
        await WriteTableAsync(archive, "Attachments.csv",
            ["Task ID", "Task", "Original filename", "Path in ZIP", "Bytes", "SHA-256"],
            workspace.Attachments.Select(attachment => new[]
            {
                Number(attachment.TaskId), tasks.GetValueOrDefault(attachment.TaskId, ""),
                attachment.OriginalFileName, AttachmentPath(attachment), Number(attachment.SizeBytes), attachment.Sha256
            }), cancellationToken);
    }

    public static string AttachmentPath(WorkspaceAttachmentExportDto attachment)
    {
        var name = string.IsNullOrWhiteSpace(attachment.OriginalFileName) ? attachment.FileName : attachment.OriginalFileName;
        var safeName = new string(name.Select(character =>
            char.IsControl(character) || "<>:\"/\\|?*".Contains(character) ||
            char.GetUnicodeCategory(character) == UnicodeCategory.Format ? '_' : character).ToArray());
        // Keep the filename (including its ID prefix) within both Windows and UTF-8 filesystem limits.
        const int maxNameBytes = 240;
        if (safeName.Length > 120 || Encoding.UTF8.GetByteCount(safeName) > maxNameBytes)
        {
            var extension = Path.GetExtension(safeName);
            extension = extension.Length <= 16 ? extension : "";
            var end = 0;
            var remaining = maxNameBytes - Encoding.UTF8.GetByteCount(extension);
            foreach (var rune in safeName.AsSpan(0, safeName.Length - extension.Length).EnumerateRunes())
            {
                if (end + rune.Utf16SequenceLength > 120 - extension.Length || rune.Utf8SequenceLength > remaining) break;
                end += rune.Utf16SequenceLength;
                remaining -= rune.Utf8SequenceLength;
            }
            safeName = safeName[..end] + extension;
        }
        safeName = safeName.Trim(' ', '.');
        return string.Create(CultureInfo.InvariantCulture,
            $"attachments/{attachment.Id:D10}-{(safeName.Length == 0 ? "attachment" : safeName)}");
    }

    private static async Task WriteGuideAsync(
        ZipArchive archive,
        WorkspaceImportRequestDto workspace,
        CancellationToken cancellationToken)
    {
        await using var writer = Open(archive, "Start here.html", Encoding.UTF8);
        var name = WebUtility.HtmlEncode(workspace.Workspace.Name);
        await writer.WriteAsync($$"""
            <!doctype html>
            <html lang="en">
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'">
            <title>Kanban Tasker workspace export</title>
            <style>
              :root { color-scheme: light dark; font: 16px/1.55 system-ui, sans-serif; }
              body { max-width: 46rem; margin: 3rem auto; padding: 0 1.25rem; overflow-wrap: anywhere; }
              li { margin-block: .55rem; }
            </style>
            <main>
              <p>Kanban Tasker workspace export</p>
              <h1>{{name}}</h1>
              <p>Extract the entire ZIP to a folder, then open this page from that folder. These files work offline.</p>
              <ul>
                <li><a href="Tasks.csv">Tasks</a> and <a href="Steps.csv">task steps</a></li>
                <li><a href="Lists.csv">Lists</a> and <a href="List%20items.csv">list items</a></li>
                <li><a href="Attachments.csv">Attachment index</a>, with filenames from the attachments folder and the task each file belongs to</li>
              </ul>
              <p>Open CSV files in Excel, Numbers, or another spreadsheet app. IDs connect related rows.</p>
              <p><code>workspace.json</code> contains the structured data, including board columns, tag definitions, task comments, note versions, dependencies, and scheduling and recurrence settings. Account and billing information, AI conversations, and notification history are outside this workspace package.</p>
            </main>
            </html>
            """.AsMemory(), cancellationToken);
    }

    private static async Task WriteTableAsync(
        ZipArchive archive, string name, string[] headers, IEnumerable<string[]> rows, CancellationToken cancellationToken)
    {
        await using var writer = Open(archive, name, SpreadsheetEncoding);
        await writer.WriteLineAsync(string.Join(',', headers).AsMemory(), cancellationToken);
        foreach (var row in rows)
        {
            await writer.WriteLineAsync(string.Join(',', row.Select(CsvCell)).AsMemory(), cancellationToken);
        }
    }

    private static StreamWriter Open(ZipArchive archive, string name, Encoding encoding) =>
        new(archive.CreateEntry(name, CompressionLevel.Optimal).Open(), encoding) { NewLine = "\r\n" };

    private static string CsvCell(string value)
    {
        // Quoting CSV fields alone does not prevent spreadsheet formula evaluation.
        var trimmed = value.AsSpan().TrimStart();
        if (value.Length > 0 && (value[0] is '\t' or '\r' or '\n' ||
            (!trimmed.IsEmpty && trimmed[0] is '=' or '+' or '-' or '@' or '＝' or '＋' or '－' or '＠')))
        {
            value = "'" + value;
        }
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Date(DateTimeOffset? value, string fallback = "") =>
        value?.ToString("O", CultureInfo.InvariantCulture) ?? fallback;
}
