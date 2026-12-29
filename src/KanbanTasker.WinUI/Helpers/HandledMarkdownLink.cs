using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace KanbanTasker.WinUI.Helpers;

internal static class HandledMarkdownLink
{
    public static void RestoreAfterClick(FrameworkElement markdown, Uri uri)
    {
        var links = Links(markdown).Where(link => link.NavigateUri == uri).ToArray();
        // The pinned Markdown toolkit suppresses a handled click by clearing NavigateUri.
        // Restore it after that click returns so an unavailable task can be retried.
        markdown.DispatcherQueue.TryEnqueueObserved(() =>
        {
            foreach (var link in links)
            {
                if (link.NavigateUri is null) link.NavigateUri = uri;
            }
        });
    }

    private static IEnumerable<Hyperlink> Links(DependencyObject root)
    {
        if (root is RichTextBlock richText)
        {
            foreach (var paragraph in richText.Blocks.OfType<Paragraph>())
                foreach (var link in InlineLinks(paragraph.Inlines)) yield return link;
        }
        if (root is TextBlock text)
        {
            foreach (var link in InlineLinks(text.Inlines)) yield return link;
        }
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            foreach (var link in Links(VisualTreeHelper.GetChild(root, index))) yield return link;
        }
    }

    private static IEnumerable<Hyperlink> InlineLinks(IEnumerable<Inline> inlines)
    {
        foreach (var inline in inlines)
        {
            if (inline is Hyperlink link) yield return link;
            else if (inline is Span span)
            {
                foreach (var child in InlineLinks(span.Inlines)) yield return child;
            }
        }
    }
}
