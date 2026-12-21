using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace SystemControlPanel.Controls;

/// <summary>
/// Лёгкий рендерер Markdown в FlowDocument для ответов модели: абзацы, заголовки, списки,
/// цитаты, инлайн-форматирование, ссылки и блоки кода с кнопкой копирования.
/// </summary>
public sealed class MarkdownView : RichTextBox
{
    public static readonly DependencyProperty MarkdownProperty =
        DependencyProperty.Register(
            nameof(Markdown),
            typeof(string),
            typeof(MarkdownView),
            new PropertyMetadata(string.Empty, OnMarkdownChanged));

    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().Build();

    private static readonly FontFamily BodyFont = new("Segoe UI");
    private static readonly FontFamily MonoFont = new("Consolas");
    // Палитра тёмной темы: серый текст на графитовом фоне.
    private static readonly Brush BodyBrush = Freeze(Color.FromRgb(0xC4, 0xCB, 0xD6));
    private static readonly Brush MutedBrush = Freeze(Color.FromRgb(0x8E, 0x99, 0xAA));
    private static readonly Brush LinkBrush = Freeze(Color.FromRgb(0x7F, 0xB3, 0xFF));
    private static readonly Brush InlineCodeBrush = Freeze(Color.FromRgb(0xE3, 0xB3, 0x7C));
    private static readonly Brush InlineCodeBackground = Freeze(Color.FromRgb(0x25, 0x2E, 0x3C));
    private static readonly Brush CodeBackground = Freeze(Color.FromRgb(0x0E, 0x14, 0x1D));
    private static readonly Brush CodeForeground = Freeze(Color.FromRgb(0xD2, 0xD9, 0xE3));
    private static readonly Brush CodeButtonBackground = Freeze(Color.FromRgb(0x2B, 0x3A, 0x52));

    public MarkdownView()
    {
        IsReadOnly = true;
        IsReadOnlyCaretVisible = false;
        IsDocumentEnabled = true;
        BorderThickness = new Thickness(0);
        Background = Brushes.Transparent;
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        IsTabStop = false;
        Padding = new Thickness(0);
        Document = CreateDocument();
    }

    public string Markdown
    {
        get => (string)GetValue(MarkdownProperty);
        set => SetValue(MarkdownProperty, value);
    }

    private static void OnMarkdownChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((MarkdownView)d).Rebuild();
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == FontSizeProperty)
        {
            Rebuild();
        }
    }

    private FlowDocument CreateDocument()
    {
        return new FlowDocument
        {
            PagePadding = new Thickness(0),
            FontFamily = BodyFont,
            FontSize = FontSize,
            Foreground = BodyBrush,
            TextAlignment = TextAlignment.Left,
        };
    }

    private void Rebuild()
    {
        var document = CreateDocument();
        var text = Markdown;
        if (!string.IsNullOrEmpty(text))
        {
            try
            {
                var parsed = Markdig.Markdown.Parse(text, Pipeline);
                RenderBlocks(document.Blocks, parsed, 0);
            }
            catch (Exception)
            {
                document.Blocks.Add(new Paragraph(new Run(text)));
            }
        }

        Document = document;
    }

    private void RenderBlocks(BlockCollection target, ContainerBlock container, int level)
    {
        foreach (var block in container)
        {
            RenderBlock(target, block, level, listMarker: null);
        }
    }

    private void RenderBlock(BlockCollection target, Markdig.Syntax.Block block, int level, string? listMarker)
    {
        switch (block)
        {
            case HeadingBlock heading:
            {
                var paragraph = NewParagraph(0, level);
                paragraph.FontWeight = FontWeights.SemiBold;
                paragraph.FontSize = FontSize + heading.Level switch { 1 => 6, 2 => 4, 3 => 2, _ => 1 };
                AddInlines(paragraph.Inlines, heading.Inline, paragraph.FontSize, bold: true, italic: false);
                target.Add(paragraph);
                break;
            }

            case ParagraphBlock paragraphBlock:
            {
                var paragraph = NewParagraph(listMarker is null ? 0 : 16, level);
                if (listMarker is not null)
                {
                    paragraph.TextIndent = -16;
                    paragraph.Inlines.Add(new Run(listMarker));
                }

                AddInlines(paragraph.Inlines, paragraphBlock.Inline, FontSize, bold: false, italic: false);
                target.Add(paragraph);
                break;
            }

            case FencedCodeBlock fenced:
                target.Add(CreateCodeBlock(fenced.Lines.ToString()));
                break;

            case CodeBlock code:
                target.Add(CreateCodeBlock(code.Lines.ToString()));
                break;

            case ListBlock list:
            {
                var ordered = list.IsOrdered;
                var index = 1;
                foreach (var item in list)
                {
                    if (item is not ListItemBlock listItem)
                    {
                        continue;
                    }

                    var marker = ordered ? (list.OrderedStart is not null ? int.TryParse(list.OrderedStart, out var start) ? start + index - 1 : index : index).ToString() + ". " : "•  ";
                    var firstBlock = true;
                    foreach (var child in listItem)
                    {
                        if (child is ListBlock nested)
                        {
                            RenderBlocks(target, nested, level + 1);
                        }
                        else
                        {
                            RenderBlock(target, child, level, listMarker: firstBlock ? marker : null);
                        }

                        firstBlock = false;
                    }

                    index++;
                }

                break;
            }

            case QuoteBlock quote:
                RenderBlocks(target, quote, level + 1);
                break;

            case ThematicBreakBlock:
            {
                var separator = new Paragraph(new Run("──────────")) { Foreground = MutedBrush, FontSize = Math.Max(8, FontSize - 2) };
                separator.Margin = new Thickness(0, 4, 0, 6);
                target.Add(separator);
                break;
            }

            case HtmlBlock html:
            {
                var paragraph = new Paragraph(new Run(html.Lines.ToString())) { Foreground = MutedBrush, FontSize = Math.Max(9, FontSize - 1) };
                target.Add(paragraph);
                break;
            }

            case ContainerBlock container:
                RenderBlocks(target, container, level);
                break;

            case LeafBlock leaf when leaf.Inline is not null:
            {
                var paragraph = NewParagraph(0, level);
                AddInlines(paragraph.Inlines, leaf.Inline, FontSize, bold: false, italic: false);
                target.Add(paragraph);
                break;
            }
        }
    }

    private Paragraph NewParagraph(double leftIndent, int level)
    {
        return new Paragraph
        {
            Margin = new Thickness(leftIndent + (level * 12), 0, 0, 6),
            LineHeight = FontSize * 1.45,
            FontSize = FontSize,
            Foreground = BodyBrush,
        };
    }

    private void AddInlines(InlineCollection target, ContainerInline? container, double fontSize, bool bold, bool italic)
    {
        if (container is null)
        {
            return;
        }

        for (var inline = container.FirstChild; inline is not null; inline = inline.NextSibling)
        {
            switch (inline)
            {
                case LiteralInline literal:
                    target.Add(MakeRun(literal.Content.ToString(), bold, italic, fontSize));
                    break;

                case EmphasisInline emphasis:
                {
                    var strong = bold || emphasis.DelimiterCount >= 2;
                    var em = italic || emphasis.DelimiterCount is 1 or 3;
                    AddInlines(target, emphasis, fontSize, strong, em);
                    break;
                }

                case CodeInline code:
                {
                    var run = MakeRun(code.Content, bold, false, fontSize - 0.5);
                    run.FontFamily = MonoFont;
                    run.Foreground = InlineCodeBrush;
                    run.Background = InlineCodeBackground;
                    target.Add(run);
                    break;
                }

                case LineBreakInline lineBreak:
                    target.Add(lineBreak.IsHard ? new LineBreak() : new Run(" "));
                    break;

                case LinkInline link:
                    AddLink(target, link, fontSize, bold, italic);
                    break;

                case AutolinkInline autolink:
                    AddHyperlink(target, autolink.Url, autolink.Url, fontSize, bold, italic);
                    break;

                case HtmlInline html:
                    target.Add(MakeRun(html.Tag, bold, italic, fontSize));
                    break;

                case HtmlEntityInline entity:
                    target.Add(MakeRun(entity.Transcoded.ToString(), bold, italic, fontSize));
                    break;

                case ContainerInline other:
                    AddInlines(target, other, fontSize, bold, italic);
                    break;

                default:
                    target.Add(MakeRun(inline.ToString() ?? string.Empty, bold, italic, fontSize));
                    break;
            }
        }
    }

    private void AddLink(InlineCollection target, LinkInline link, double fontSize, bool bold, bool italic)
    {
        if (link.IsImage)
        {
            AddInlines(target, link, fontSize, bold, italic);
            return;
        }

        if (Uri.TryCreate(link.Url, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            var text = link.FirstChild is null ? uri.AbsoluteUri : GetPlainText(link);
            AddHyperlink(target, text, uri.AbsoluteUri, fontSize, bold, italic);
        }
        else
        {
            AddInlines(target, link, fontSize, bold, italic);
        }
    }

    private void AddHyperlink(InlineCollection target, string text, string url, double fontSize, bool bold, bool italic)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            target.Add(MakeRun(text, bold, italic, fontSize));
            return;
        }

        var hyperlink = new Hyperlink(new Run(text))
        {
            NavigateUri = uri,
            Foreground = LinkBrush,
            ToolTip = uri.AbsoluteUri,
            FontSize = fontSize,
        };
        if (bold)
        {
            hyperlink.FontWeight = FontWeights.SemiBold;
        }

        if (italic)
        {
            hyperlink.FontStyle = FontStyles.Italic;
        }

        hyperlink.RequestNavigate += OnRequestNavigate;
        target.Add(hyperlink);
    }

    private string GetPlainText(ContainerInline container)
    {
        var parts = new System.Collections.Generic.List<string>();
        for (var inline = container.FirstChild; inline is not null; inline = inline.NextSibling)
        {
            if (inline is LiteralInline literal)
            {
                parts.Add(literal.Content.ToString());
            }
        }

        return parts.Count == 0 ? container.ToString() ?? string.Empty : string.Concat(parts);
    }

    private void OnRequestNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        try
        {
            if (e.Uri.Scheme == Uri.UriSchemeHttp || e.Uri.Scheme == Uri.UriSchemeHttps)
            {
                Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
            }
        }
        catch (Exception)
        {
            // Открытие браузера — необязательное действие, ошибку не показываем.
        }

        e.Handled = true;
    }

    private static Run MakeRun(string text, bool bold, bool italic, double fontSize)
    {
        return new Run(text)
        {
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            FontStyle = italic ? FontStyles.Italic : FontStyles.Normal,
            FontSize = Math.Max(8, fontSize),
            Foreground = BodyBrush,
        };
    }

    private BlockUIContainer CreateCodeBlock(string code)
    {
        var border = new Border
        {
            Background = CodeBackground,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 4, 0, 8),
        };

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var copyButton = new Button
        {
            Content = "Копировать",
            HorizontalAlignment = HorizontalAlignment.Right,
            Padding = new Thickness(8, 1, 8, 1),
            FontSize = 11,
            Foreground = Brushes.White,
            Background = CodeButtonBackground,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            Tag = code,
            ToolTip = "Скопировать блок кода в буфер обмена",
        };
        copyButton.Click += OnCopyCodeClick;
        grid.Children.Add(copyButton);

        var text = new TextBlock
        {
            Text = code.TrimEnd('\n', '\r'),
            FontFamily = MonoFont,
            FontSize = Math.Max(9.5, FontSize - 1.5),
            Foreground = CodeForeground,
            TextWrapping = TextWrapping.NoWrap,
            Margin = new Thickness(0, 6, 0, 0),
        };
        Grid.SetRow(text, 1);
        var scroll = new ScrollViewer
        {
            Content = text,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = 340,
        };
        Grid.SetRow(scroll, 1);
        grid.Children.Add(scroll);

        border.Child = grid;
        return new BlockUIContainer(border);
    }

    private void OnCopyCodeClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string code })
        {
            try
            {
                Clipboard.SetText(code);
            }
            catch (Exception)
            {
                // Буфер обмена может быть занят другим приложением — молча игнорируем.
            }
        }
    }

    private static SolidColorBrush Freeze(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
