using System.IO.Compression;
using System.Text;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Api.Tests;

public sealed class WorkspacePackageContentsTests
{
    [Fact]
    public void AttachmentPath_PreservesExtensionAndFitsUtf8FileSystems()
    {
        var attachment = new WorkspaceAttachmentExportDto
        {
            Id = 12,
            OriginalFileName = "../a\\b:\u202e" + new string('界', 90) + ".pdf"
        };
        var path = WorkspacePackageContents.AttachmentPath(attachment);
        Assert.StartsWith("attachments/0000000012-", path);
        Assert.EndsWith(".pdf", path);
        var segments = path.Split('/');
        Assert.Equal(2, segments.Length);
        var name = segments[1];
        Assert.InRange(Encoding.UTF8.GetByteCount(name), 1, 255);
        Assert.DoesNotContain('\u202e', name);
        Assert.DoesNotContain('\\', name);
        Assert.DoesNotContain(':', name);
    }

    [Fact]
    public async Task Package_EncodesGuideAndPreservesQuotedMultilineTextAsSpreadsheetData()
    {
        var workspace = new WorkspaceImportRequestDto
        {
            Workspace = new() { Name = "A < B & C" },
            Tasks = [new() { Id = 1, Title = "  =1+1", Description = "line, \"one\"\r\nnext" }]
        };
        using var bytes = new MemoryStream();
        using (var archive = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            await WorkspacePackageContents.WriteGuideAndTablesAsync(archive, workspace, CancellationToken.None);
        }

        bytes.Position = 0;
        using var zip = new ZipArchive(bytes, ZipArchiveMode.Read);
        using var html = new StreamReader(zip.GetEntry("Start here.html")!.Open());
        Assert.Contains("A &lt; B &amp; C", await html.ReadToEndAsync());
        using var csv = new StreamReader(zip.GetEntry("Tasks.csv")!.Open());
        Assert.Contains("\"'  =1+1\",\"line, \"\"one\"\"\r\nnext\"", await csv.ReadToEndAsync());
    }
}
