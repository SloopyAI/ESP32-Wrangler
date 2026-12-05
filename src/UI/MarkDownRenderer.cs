using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace ESP32_Wrangler.UI
{
    public static class MarkDownRenderer
    {
        public static FlowDocument Render(string markdownText, string basePath = "", Func<string, Stream?>? imageResolver = null)
        {
            var doc = new FlowDocument
            {
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 15, // Slightly larger for better legibility
                Foreground = (Brush)Application.Current.Resources["TextMain"],
                TextAlignment = TextAlignment.Left,
                PagePadding = new Thickness(20)
            };

            // Enhance text sharpening for better contrast on all monitors
            TextOptions.SetTextFormattingMode(doc, TextFormattingMode.Display);
            TextOptions.SetTextRenderingMode(doc, TextRenderingMode.ClearType);

            var lines = markdownText.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);
            var currentList = (List?)null;
            
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                string trimmed = line.Trim();

                // --- Code Block (Triple Backtick) ---
                if (trimmed.StartsWith("```"))
                {
                    currentList = null;
                    var codeBlock = new Paragraph
                    {
                        FontFamily = new FontFamily("Consolas"),
                        FontSize = 15,
                        Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#121214")),
                        Padding = new Thickness(12),
                        Margin = new Thickness(0, 8, 0, 12),
                        BorderThickness = new Thickness(1),
                        BorderBrush = (Brush)Application.Current.Resources["BorderMain"],
                        Foreground = Brushes.White
                    };

                    i++; // Skip the opening ``` line
                    while (i < lines.Length && !lines[i].Trim().StartsWith("```"))
                    {
                        // Use original line to preserve leading spaces in ASCII art
                        codeBlock.Inlines.Add(new Run(lines[i] + "\n")); 
                        i++;
                    }
                    doc.Blocks.Add(codeBlock);
                    continue;
                }

                if (string.IsNullOrWhiteSpace(trimmed))
                {
                    if (currentList != null)
                    {
                        bool nextIsListItem = false;
                        for (int j = i + 1; j < lines.Length; j++)
                        {
                            string nextTrimmed = lines[j].Trim();
                            if (string.IsNullOrWhiteSpace(nextTrimmed)) continue;
                            nextIsListItem = nextTrimmed.StartsWith("- ") || nextTrimmed.StartsWith("* ");
                            break;
                        }
                        if (nextIsListItem) continue;
                    }

                    currentList = null;
                    // Draw a smaller gap for empty lines (compact mode)
                    doc.Blocks.Add(new Paragraph(new Run("")) { Margin = new Thickness(0, 2, 0, 2), FontSize = 4 });
                    continue;
                }

                // --- Image Detection ---
                var imgMatch = Regex.Match(trimmed, @"!\[(.*?)\]\((.*?)\)");
                if (imgMatch.Success)
                {
                    currentList = null;
                    string altText = imgMatch.Groups[1].Value;
                    string rawPath = Uri.UnescapeDataString(imgMatch.Groups[2].Value);
                    string path = rawPath;
                    
                    try {
                        if (!Path.IsPathRooted(path) && !string.IsNullOrEmpty(basePath))
                            path = Path.Combine(basePath, path);

                        System.Windows.Media.Imaging.BitmapImage? bitmap = null;

                        if (File.Exists(path))
                        {
                            bitmap = new System.Windows.Media.Imaging.BitmapImage();
                            bitmap.BeginInit();
                            bitmap.UriSource = new Uri(path, UriKind.Absolute);
                            bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                            bitmap.EndInit();
                            bitmap.Freeze();
                        }
                        else if (imageResolver != null)
                        {
                            using var resolvedStream = imageResolver(rawPath);
                            if (resolvedStream != null)
                            {
                                using var ms = new MemoryStream();
                                resolvedStream.CopyTo(ms);
                                ms.Position = 0;

                                bitmap = new System.Windows.Media.Imaging.BitmapImage();
                                bitmap.BeginInit();
                                bitmap.StreamSource = ms;
                                bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                                bitmap.EndInit();
                                bitmap.Freeze();
                            }
                        }

                        if (bitmap != null)
                        {
                            bool isIcon = altText.Equals("Project Icon", StringComparison.OrdinalIgnoreCase);
                            var img = new System.Windows.Controls.Image { 
                                Source = bitmap, 
                                Width = isIcon ? 140 : double.NaN, 
                                Height = isIcon ? 140 : double.NaN,
                                MaxWidth = isIcon ? 140 : 850,
                                HorizontalAlignment = HorizontalAlignment.Left,
                                Margin = new Thickness(0, 10, 0, 15),
                                Stretch = Stretch.Uniform
                            };
                            doc.Blocks.Add(new BlockUIContainer(img));
                            continue;
                        }
                        else
                        {
                            // Placeholder for missing images - skip if it's the Project Icon and missing
                            if (altText == "Project Icon") continue;

                            var placeholder = new Paragraph(new Run($"🖼️ [{altText} missing: {Path.GetFileName(path)}]") { 
                                Foreground = Brushes.Gray, 
                                FontStyle = FontStyles.Italic 
                            }) { Margin = new Thickness(0, 5, 0, 10) };
                            doc.Blocks.Add(placeholder);
                            continue;
                        }
                    } catch { /* Final fallback if something is truly broken */ }
                }

                // --- Table Block Detection ---
                bool isTableCandidate = trimmed.Contains("|");
                bool hasSeparator = i + 1 < lines.Length && Regex.IsMatch(lines[i + 1], @"^[\|\s\-\:\+]+$") && lines[i + 1].Contains("-");

                if (isTableCandidate && hasSeparator)
                {
                    currentList = null;
                    var table = new Table { CellSpacing = 0, Margin = new Thickness(0, 10, 0, 10), BorderThickness = new Thickness(1), BorderBrush = (Brush)Application.Current.Resources["TableBorder"] };
                    
                    // Header Row
                    var headerRow = ParseTableRow(line, true);

                    // Add columns with specific fixed widths (Total ~600 for compact look)
                    int colCount = headerRow.Cells.Count;
                    for (int c = 0; c < colCount; c++)
                    {
                        double width = colCount switch {
                            2 => (c == 0) ? 200 : 400,
                            3 => (c == 0) ? 100 : (c == 1 ? 200 : 300),
                            _ => 150
                        };
                        table.Columns.Add(new TableColumn { Width = new GridLength(width) });
                    }

                    var group = new TableRowGroup();
                    group.Rows.Add(headerRow);
                    table.RowGroups.Add(group);

                    // Skip the separator line
                    i++;

                    // Data Rows
                    var dataGroup = new TableRowGroup();
                    while (i + 1 < lines.Length && lines[i + 1].Trim().StartsWith("|"))
                    {
                        i++;
                        dataGroup.Rows.Add(ParseTableRow(lines[i], false));
                    }
                    table.RowGroups.Add(dataGroup);
                    doc.Blocks.Add(table);
                    continue;
                }

                // --- Headers ---
                if (trimmed.StartsWith("#"))
                {
                    currentList = null;
                    doc.Blocks.Add(ParseHeader(trimmed));
                    continue;
                }

                // --- Horizontal Rule ---
                if (trimmed == "---" || trimmed == "___" || trimmed == "***")
                {
                    currentList = null;
                    doc.Blocks.Add(new BlockUIContainer(new System.Windows.Shapes.Rectangle { Height = 1, Fill = (Brush)Application.Current.Resources["BorderMain"], Margin = new Thickness(0, 10, 0, 10) }));
                    continue;
                }

                // --- Lists (Bullet) ---
                if (trimmed.StartsWith("- ") || trimmed.StartsWith("* "))
                {
                    if (currentList == null)
                    {
                        currentList = new List { Padding = new Thickness(20, 0, 0, 0), Margin = new Thickness(0, 2, 0, 8) };
                        doc.Blocks.Add(currentList);
                    }
                    var item = new ListItem { Margin = new Thickness(0, 0, 0, 10) };
                    var p = new Paragraph { Margin = new Thickness(0) };
                    p.Inlines.AddRange(ParseInline(trimmed.Substring(2)));
                    item.Blocks.Add(p);
                    currentList.ListItems.Add(item);
                    continue;
                }
                else
                {
                    currentList = null;
                }

                // --- Paragraph ---
                var pg = new Paragraph { Margin = new Thickness(0, 0, 0, 10) };
                pg.Inlines.AddRange(ParseInline(trimmed));
                doc.Blocks.Add(pg);
            }

            return doc;
        }

        private static TableRow ParseTableRow(string line, bool isHeader)
        {
            var row = new TableRow();
            var trimmedLine = line.Trim().Trim('|');
            var cells = trimmedLine.Split('|');

            foreach (var cellText in cells)
            {
                var p = new Paragraph();
                p.Inlines.AddRange(ParseInline(cellText.Trim()));
                
                var cell = new TableCell(p) { Padding = new Thickness(10, 4, 10, 4) };
                cell.BorderBrush = (Brush)Application.Current.Resources["TableBorder"];
                
                if (isHeader)
                {
                    cell.FontWeight = FontWeights.Bold;
                    cell.Foreground = (Brush)Application.Current.Resources["TextMain"];
                    cell.BorderThickness = new Thickness(0, 0, 1, 2);
                }
                else
                {
                    cell.BorderThickness = new Thickness(0, 0, 1, 1);
                }
                row.Cells.Add(cell);
            }
            return row;
        }

        private static Paragraph ParseHeader(string line)
        {
            int level = 0;
            while (level < line.Length && line[level] == '#') level++;
            string text = line.Substring(level).Trim();

            var p = new Paragraph { Margin = new Thickness(0, 15, 0, 10) };
            var inlines = ParseInline(text);

            var headerBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#00E5FF")); // Vibrant Electric Cyan
            headerBrush.Freeze();

            double fontSize = level switch { 1 => 28, 2 => 22, 3 => 18, _ => 16 };

            foreach (var inline in inlines)
            {
                inline.FontSize = fontSize;
                inline.FontWeight = FontWeights.Bold;
                if (inline is Run r && (r.Foreground == (Brush)Application.Current.Resources["TextMain"] || r.Foreground == null))
                {
                    r.Foreground = headerBrush;
                }
                p.Inlines.Add(inline);
            }

            return p;
        }

        private static IEnumerable<Inline> ParseInline(string text)
        {
            var inlines = new List<Inline>();
            // Pattern handles HTML color/size tags (<font ...>, <span ...>), links [text](url), bold **text**, italic *text*, and inline code `text`
            string pattern = @"(<font\s+(?:[^>]*?\bcolor=[""'](?<fontColor>#?[a-zA-Z0-9]+)[""']|[^>]*?\bsize=[""'](?<fontSize>\d+)[""'])*[^>]*>(?<fontText>.*?)</font>)|(<span\s+style=[""'](?<spanStyle>[^""']+)[""']>(?<spanText>.*?)</span>)|(\[(.*?)\]\((.*?)\))|(\*\*.*?\*\*)|(\*.*?\*)|(`.*?`)";
            var matches = Regex.Matches(text, pattern, RegexOptions.IgnoreCase | RegexOptions.Singleline);
            
            int lastIndex = 0;
            var textMain = (Brush)Application.Current.Resources["TextMain"];

            // Ultra-bright electric cyan brushes for dark mode legibility
            var codeBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#00F0FF")); // Neon Bright Cyan
            codeBrush.Freeze();
            var linkBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#00E5FF")); // Vibrant Electric Cyan
            linkBrush.Freeze();

            foreach (Match match in matches)
            {
                if (match.Index > lastIndex)
                {
                    inlines.Add(new Run(text.Substring(lastIndex, match.Index - lastIndex)) { Foreground = textMain });
                }

                string content = match.Value;

                if (content.StartsWith("<font", StringComparison.OrdinalIgnoreCase) || content.StartsWith("<span", StringComparison.OrdinalIgnoreCase))
                {
                    string colorStr = "";
                    string sizeStr = "";
                    string innerText = "";

                    if (content.StartsWith("<font", StringComparison.OrdinalIgnoreCase))
                    {
                        colorStr = match.Groups["fontColor"].Value;
                        sizeStr = match.Groups["fontSize"].Value;
                        innerText = match.Groups["fontText"].Value;
                    }
                    else
                    {
                        string style = match.Groups["spanStyle"].Value;
                        innerText = match.Groups["spanText"].Value;

                        var cMatch = Regex.Match(style, @"color:\s*(#?[a-zA-Z0-9]+)", RegexOptions.IgnoreCase);
                        if (cMatch.Success) colorStr = cMatch.Groups[1].Value;

                        var sMatch = Regex.Match(style, @"font-size:\s*(\d+)", RegexOptions.IgnoreCase);
                        if (sMatch.Success) sizeStr = sMatch.Groups[1].Value;
                    }

                    Brush? customBrush = null;
                    if (!string.IsNullOrEmpty(colorStr))
                    {
                        try
                        {
                            var c = (Color)ColorConverter.ConvertFromString(colorStr);
                            var b = new SolidColorBrush(c);
                            b.Freeze();
                            customBrush = b;
                        }
                        catch { }
                    }

                    double? customSize = null;
                    if (double.TryParse(sizeStr, out double sz) && sz > 0)
                    {
                        customSize = sz;
                    }

                    var nestedInlines = ParseInline(innerText);
                    foreach (var childInline in nestedInlines)
                    {
                        if (childInline is Run childRun)
                        {
                            if (customBrush != null && (childRun.Foreground == textMain || childRun.Foreground == null))
                                childRun.Foreground = customBrush;
                            if (customSize.HasValue)
                                childRun.FontSize = customSize.Value;
                        }
                        inlines.Add(childInline);
                    }
                }
                else if (content.StartsWith("["))
                {
                    // Markdown Link: [displayText](url)
                    string linkText = match.Groups[7].Value;
                    var linkRun = new Run(linkText) { 
                        Foreground = linkBrush,
                        TextDecorations = TextDecorations.Underline
                    };
                    inlines.Add(linkRun);
                }
                else if (content.StartsWith("**"))
                {
                    inlines.Add(new Run(content.Trim('*')) { FontWeight = FontWeights.Bold, Foreground = textMain });
                }
                else if (content.StartsWith("*"))
                {
                     inlines.Add(new Run(content.Trim('*')) { FontStyle = FontStyles.Italic, Foreground = textMain });
                }
                else if (content.StartsWith("`"))
                {
                    inlines.Add(new Run(content.Trim('`')) { 
                        FontFamily = new FontFamily("Consolas"), 
                        Background = (Brush)Application.Current.Resources["BtnBg"],
                        Foreground = codeBrush
                    });
                }
                lastIndex = match.Index + match.Length;
            }

            if (lastIndex < text.Length)
            {
                inlines.Add(new Run(text.Substring(lastIndex)) { Foreground = textMain });
            }

            return inlines;
        }
    }
}
