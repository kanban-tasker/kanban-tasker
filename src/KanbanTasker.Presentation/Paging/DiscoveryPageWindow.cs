namespace KanbanTasker.Presentation.Paging;

/// <summary>Keeps a discovery window fixed while its continuation cursor is in use.</summary>
public sealed class DiscoveryPageWindow
{
    private int? _visibleId;
    private int? _anchorId;
    private string? _publishedVersion;
    private int? _publishedFirstId;

    public long Generation { get; private set; }
    public long ResetGeneration { get; private set; }
    public int? VisibleId => _visibleId;

    public void RememberVisible(int? id)
    {
        if (id is > 0) _visibleId = id;
    }

    public int? Capture(string? cursor)
    {
        if (cursor is null) _anchorId = _visibleId;
        return _anchorId;
    }

    public bool Publish(string? version, int? firstId)
    {
        if (firstId is null) return false;
        if (_publishedVersion == version && _publishedFirstId == firstId) return false;
        _publishedVersion = version;
        _publishedFirstId = firstId;
        Generation++;
        return true;
    }

    public void Reset()
    {
        Generation++;
        ResetGeneration++;
        _visibleId = null;
        _anchorId = null;
        _publishedVersion = null;
        _publishedFirstId = null;
    }
}
