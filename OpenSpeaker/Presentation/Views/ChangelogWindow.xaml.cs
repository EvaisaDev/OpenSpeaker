using System.Diagnostics.CodeAnalysis;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Navigation;
namespace OpenSpeaker.Presentation.Views
{
	internal sealed partial class ChangelogWindow : System.Windows.Window
	{
		[GeneratedRegex(@"^\s*([-*_])(\s*\1){2,}\s*$")]
		private static partial Regex HorizontalRuleRegex();
		[GeneratedRegex(@"^\s*[-*+]\s+(.*)$")]
		private static partial Regex BulletRegex();

		[GeneratedRegex(@"\*\*(?<bold>.+?)\*\*|(?<!\*)\*(?<italic>[^*]+?)\*(?!\*)|`(?<code>.+?)`|\[(?<linkText>.+?)\]\((?<linkUrl>.+?)\)")]
		private static partial Regex InlinePattern();

		public ChangelogWindow(string version, string markdown)
		{
			InitializeComponent();
			VersionLabel.Text = "Updated to v" + version;
			Render(markdown);
		}

		private void Render(string markdown)
		{
			foreach (string rawLine in markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
			{
				string line = rawLine.TrimEnd();

				if (string.IsNullOrWhiteSpace(line))
				{
					_ = ContentPanel.Children.Add(new Border { Height = 6 });
					continue;
				}

				if (char.IsWhiteSpace(line[0]))
				{
					_ = ContentPanel.Children.Add(Indented(line.TrimStart()));
					continue;
				}

				if (HorizontalRuleRegex().IsMatch(line))
				{
					_ = ContentPanel.Children.Add(new Border
					{
						Height = 1,
						Margin = new Thickness(0, 8, 0, 8),
						Background = (System.Windows.Media.Brush?)TryFindResource("BorderBrush0")
					});
					continue;
				}

				if (line.StartsWith("### ", StringComparison.CurrentCulture))
				{
					_ = ContentPanel.Children.Add(Header(line[4..], 14, new Thickness(0, 8, 0, 2)));
					continue;
				}

				if (line.StartsWith("## ", StringComparison.CurrentCulture))
				{
					_ = ContentPanel.Children.Add(Header(line[3..], 16, new Thickness(0, 10, 0, 4)));
					continue;
				}

				if (line.StartsWith("# ", StringComparison.CurrentCulture))
				{
					_ = ContentPanel.Children.Add(Header(line[2..], 18, new Thickness(0, 10, 0, 4)));
					continue;
				}

				if (line.StartsWith("> ", StringComparison.CurrentCulture))
				{
					_ = ContentPanel.Children.Add(Quote(line[2..]));
					continue;
				}

				Match bullet = BulletRegex().Match(line);
				if (bullet.Success)
				{
					_ = ContentPanel.Children.Add(Bullet(bullet.Groups[1].Value));
					continue;
				}

				_ = ContentPanel.Children.Add(Paragraph(line));
			}
		}

		private static TextBlock Header(string text, double size, Thickness margin)
		{
			TextBlock tb = new()
			{
				FontSize = size,
				FontWeight = FontWeights.Bold,
				TextWrapping = TextWrapping.Wrap,
				Margin = margin
			};
			AddInlines(tb.Inlines, text);
			return tb;
		}

		private static TextBlock Paragraph(string text)
		{
			TextBlock tb = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) };
			AddInlines(tb.Inlines, text);
			return tb;
		}

		private TextBlock Quote(string text)
		{
			TextBlock tb = new()
			{
				TextWrapping = TextWrapping.Wrap,
				Margin = new Thickness(8, 2, 0, 2),
				Foreground = (System.Windows.Media.Brush?)TryFindResource("TextSecondary")
					?? (System.Windows.Media.Brush?)TryFindResource("TextPrimary")
			};
			AddInlines(tb.Inlines, text);
			return tb;
		}

		private TextBlock Indented(string text)
		{
			TextBlock tb = new()
			{
				TextWrapping = TextWrapping.Wrap,
				Margin = new Thickness(22, 1, 0, 2),
				Foreground = (System.Windows.Media.Brush?)TryFindResource("TextSecondary")
					?? (System.Windows.Media.Brush?)TryFindResource("TextPrimary")
			};
			AddInlines(tb.Inlines, text);
			return tb;
		}

		private static Grid Bullet(string text)
		{
			Grid grid = new() { Margin = new Thickness(2, 1, 0, 1) };
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

			TextBlock dot = new() { Text = "•", Margin = new Thickness(0, 0, 8, 0) };
			Grid.SetColumn(dot, 0);

			TextBlock body = new() { TextWrapping = TextWrapping.Wrap };
			AddInlines(body.Inlines, text);
			Grid.SetColumn(body, 1);

			_ = grid.Children.Add(dot);
			_ = grid.Children.Add(body);
			return grid;
		}

		private static void AddInlines(InlineCollection target, string text)
		{
			int pos = 0;
			foreach (Match m in InlinePattern().Matches(text))
			{
				if (m.Index > pos)
				{
					target.Add(new Run(text[pos..m.Index]));
				}

				if (m.Groups["bold"].Success)
				{
					Bold bold = new();
					AddInlines(bold.Inlines, m.Groups["bold"].Value);
					target.Add(bold);
				}
				else if (m.Groups["italic"].Success)
				{
					Italic italic = new();
					AddInlines(italic.Inlines, m.Groups["italic"].Value);
					target.Add(italic);
				}
				else if (m.Groups["code"].Success)
				{
					target.Add(new Run(m.Groups["code"].Value) { FontFamily = new System.Windows.Media.FontFamily("Consolas") });
				}
				else if (m.Groups["linkText"].Success)
				{
					Hyperlink link = new() { NavigateUri = TryUri(m.Groups["linkUrl"].Value) };
					AddInlines(link.Inlines, m.Groups["linkText"].Value);
					link.RequestNavigate += OnNavigate;
					target.Add(link);
				}

				pos = m.Index + m.Length;
			}

			if (pos < text.Length)
			{
				target.Add(new Run(text[pos..]));
			}
		}

		private static System.Uri? TryUri(string value)
		{
			return System.Uri.TryCreate(value, System.UriKind.Absolute, out Uri? uri) ? uri : null;
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private static void OnNavigate(object sender, RequestNavigateEventArgs e)
		{
			if (e.Uri == null)
			{
				return;
			}

			try { _ = Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); }
			catch { }
			e.Handled = true;
		}

		private void Close_Click(object sender, RoutedEventArgs e)
		{
			Close();
		}
	}
}
