using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace LeXtudio.Translation;

/// <summary>What a <see cref="MarkdownBlock"/> is.</summary>
public enum MarkdownKind { FrontMatter, Heading, Paragraph, ListItem, TableRow, ContainerTitle }

/// <summary>A piece of a page that is translated as one text.</summary>
/// <param name="Shape">The kind with its level or name: two pages with the same shapes in the same order have the same structure.</param>
/// <param name="Path">The anchor of a heading, or the path of a value in the front matter; else empty.</param>
/// <param name="IsFixed">Whether <paramref name="Path"/> alone is the key.</param>
/// <param name="Text">The text; a line break that means only a space is one.</param>
/// <param name="Lines">The text with the line breaks of the file, without what stands before each line.</param>
/// <param name="Indent">What stands before each line but the first.</param>
/// <param name="IsTranslated">False for a text that is only code.</param>
public sealed record MarkdownBlock(MarkdownKind Kind, string Shape, string Path, bool IsFixed, string Text, string Lines, int Start, int Length, string Indent, bool IsTranslated, char Quote = '\0');

/// <summary>
/// A Markdown page as texts to translate and the rest, which is copied: code, HTML, comments, link definitions, the lines of
/// containers and what the front matter says beside its texts. Written without a translation it is the same page again.
/// </summary>
public sealed class MarkdownPage
{
	public const string FileExtension = ".md";
	public static bool IsPage(string path) => path.EndsWith(FileExtension, StringComparison.OrdinalIgnoreCase);

	/// <summary>The section of what stands before the first heading.</summary>
	public const string Top = "top";

	static readonly HashSet<string> TranslatedValues = new(StringComparer.Ordinal) { "title", "description", "text", "tagline", "details", "alt", "linkText" };
	static readonly Regex Fence = new(@"^(?<open>`{3,}|~{3,})");
	static readonly Regex HeadingLine = new(@"^(?<level>#{1,6})[ \t]+(?<text>.*?)(?<end>[ \t]*(?:\{#(?<anchor>[^}\s]+)\})?[ \t]*)$");
	static readonly Regex ItemMarker = new(@"^(?:[-*+]|(?<number>\d{1,9})[.)])[ \t]+(?:\[[ xX]\][ \t]+)?(?=\S)");
	static readonly Regex ContainerLine = new(@"^(?<open>:{3,}[ \t]*\S*[ \t]*)(?<title>.*?)[ \t]*$");
	static readonly Regex RegionStart = new(@"^<!--\s*(?<name>[\w-]+)\s*:");
	static readonly Regex InlineTag = new(@"^<(?:/?(?:a|abbr|b|br|code|em|i|img|kbd|mark|s|small|span|strong|sub|sup|u)\b|https?:|mailto:)", RegexOptions.IgnoreCase);
	static readonly Regex Definition = new(@"^\[[^\]]+\]:[ \t]*\S");
	static readonly Regex TableDelimiter = new(@"^\|?[ \t]*:?-+:?[ \t]*(?:\|[ \t]*:?-+:?[ \t]*)*\|?[ \t]*$");
	static readonly Regex Value = new(@"^(?<indent> *)(?<item>- +)?(?<key>[\w-]+):(?<space>[ \t]*)(?<value>.*?)[ \t]*$");
	/// <summary>Code, link targets, tags and addresses: what has no words.</summary>
	static readonly Regex NoWords = new(@"(`+)(?!`).+?(?<!`)\1(?!`)|(?<=\])\([^()\s]*(?:\([^()]*\)[^()\s]*)*(?=[\s)])|<[^>\s][^>]*>|https?://\S+|\{#[^}]+\}", RegexOptions.Singleline);

	readonly string text;
	readonly List<MarkdownBlock> blocks = new();
	readonly List<(string Name, int Start, int Length)> regions = new();

	public MarkdownPage(string text)
	{
		this.text = text;
		Read();
	}

	/// <summary>All texts in the order of the page, also those with nothing to translate.</summary>
	public IReadOnlyList<MarkdownBlock> Blocks => blocks;

	/// <summary>The addresses of the headings, in their order.</summary>
	public IEnumerable<string> Anchors => blocks.Where(b => b.Kind == MarkdownKind.Heading).Select(b => b.Path);

	void Read()
	{
		var lines = new List<(int Start, int End)>();
		for (var i = 0; i < text.Length;) {
			var end = text.IndexOf('\n', i);
			if (end < 0) end = text.Length;
			lines.Add((i, end > i && text[end - 1] == '\r' ? end - 1 : end));
			i = end + 1;
		}
		var line = 0;
		if (lines.Count > 0 && Line(0) == "---") {
			var close = 1;
			while (close < lines.Count && Line(close) != "---") close++;
			if (close < lines.Count) {
				ReadFrontMatter(lines.GetRange(1, close - 1));
				line = close + 1;
			}
		}
		var anchors = new HashSet<string>(StringComparer.Ordinal);
		int listIndent = -1; // where the text of the innermost list item starts, -1 outside a list
		var afterBlank = true;
		for (; line < lines.Count; line++) {
			var (start, end) = lines[line];
			var prefix = PrefixOf(line);
			var at = start + prefix.Length;
			var rest = text[at..end];
			if (rest.Trim().Length == 0) { afterBlank = true; continue; }
			var isQuote = prefix.Contains('>');
			if (!isQuote && prefix.Length == 0 && afterBlank && !ItemMarker.IsMatch(rest)) listIndent = -1;
			// Four more spaces than the text around it: code.
			if (!isQuote && afterBlank && Width(prefix) >= Math.Max(listIndent, 0) + 4 && !ItemMarker.IsMatch(rest)) continue;
			afterBlank = false;

			if (Fence.Match(rest) is { Success: true } fence) {
				var open = fence.Groups["open"].Value;
				while (++line < lines.Count) {
					var inner = text[lines[line].Start..lines[line].End].Trim(' ', '\t', '>');
					if (inner.Length >= open.Length && inner.All(c => c == open[0])) break;
				}
				continue;
			}
			if (RegionStart.Match(rest) is { Success: true } region) {
				var closing = "<!-- /" + region.Groups["name"].Value + " -->";
				var last = line + 1;
				while (last < lines.Count && Line(last).Trim() != closing) last++;
				if (last < lines.Count) {
					regions.Add((region.Groups["name"].Value, start, lines[last].End - start));
					line = last;
					continue;
				}
			}
			if (rest.StartsWith("<!--", StringComparison.Ordinal)) {
				var close = text.IndexOf("-->", at, StringComparison.Ordinal);
				while (line + 1 < lines.Count && close >= lines[line].End) line++;
				continue;
			}
			if (rest[0] == '<' && !InlineTag.IsMatch(rest)) {
				var raw = Regex.Match(rest, @"^<(script|style|pre|textarea)\b", RegexOptions.IgnoreCase);
				if (raw.Success) {
					var close = text.IndexOf("</" + raw.Groups[1].Value, at, StringComparison.OrdinalIgnoreCase);
					while (line + 1 < lines.Count && close >= lines[line].End) line++;
				} else {
					while (line + 1 < lines.Count && Line(line + 1).Trim().Length > 0) line++;
				}
				continue;
			}
			if (Definition.IsMatch(rest) || Regex.IsMatch(rest, @"^(?:-[ \t]*){3,}$|^(?:\*[ \t]*){3,}$|^(?:_[ \t]*){3,}$")) continue;
			if (rest.StartsWith(":::", StringComparison.Ordinal)) {
				var container = ContainerLine.Match(rest);
				var title = container.Groups["title"];
				if (title.Length > 0) Add(MarkdownKind.ContainerTitle, "::: ", "", false, title.Value, title.Value, at + title.Index, title.Length, "");
				afterBlank = true;
				continue;
			}
			if (HeadingLine.Match(rest) is { Success: true } heading) {
				var title = heading.Groups["text"];
				var anchor = heading.Groups["anchor"].Success ? heading.Groups["anchor"].Value : SlugOf(title.Value);
				var unique = anchor;
				for (var i = 1; !anchors.Add(unique); i++) unique = anchor + "-" + i;
				Add(MarkdownKind.Heading, "h" + heading.Groups["level"].Length, unique, true, title.Value, title.Value, at + title.Index, title.Length, "");
				listIndent = -1;
				afterBlank = true;
				continue;
			}
			if (rest[0] == '|') {
				var row = rest.TrimEnd();
				if (!TableDelimiter.IsMatch(row)) Add(MarkdownKind.TableRow, "|", "", false, row, row, at, row.Length, "");
				continue;
			}

			var kind = MarkdownKind.Paragraph;
			var shape = isQuote ? ">" : "p";
			var indent = prefix;
			if (ItemMarker.Match(rest) is { Success: true } marker) {
				kind = MarkdownKind.ListItem;
				shape = "-" + (isQuote ? ">" : "") + (Width(prefix) > 0 && !isQuote ? "+" : "");
				at += marker.Length;
				// The text of a task starts after its box, but the next lines are below the box.
				var bullet = Regex.Match(rest, @"^\S+[ \t]+").Length;
				listIndent = Width(prefix) + bullet;
				indent = prefix + new string(' ', bullet);
			}
			var first = text[at..end];
			if (kind == MarkdownKind.ListItem && (Fence.IsMatch(first) || first.StartsWith("<!--", StringComparison.Ordinal))) {
				if (Fence.Match(first) is { Success: true } inItem)
					while (++line < lines.Count && !Line(line).Trim().StartsWith(inItem.Groups["open"].Value, StringComparison.Ordinal)) { }
				continue;
			}
			var parts = new List<string> { first };
			while (line + 1 < lines.Count && Continues(line + 1, kind == MarkdownKind.ListItem || listIndent >= 0)) {
				line++;
				var next = PrefixOf(line);
				if (parts.Count == 1) indent = next;
				parts.Add(text[(lines[line].Start + next.Length)..lines[line].End]);
			}
			parts[^1] = parts[^1].TrimEnd();
			Add(kind, shape, "", false, Joined(parts), string.Join("\n", parts), at, lines[line].Start - at + text[lines[line].Start..lines[line].End].TrimEnd().Length, indent);
		}

		string Line(int i) => text[lines[i].Start..lines[i].End];
		string PrefixOf(int i) => Regex.Match(Line(i), @"^[ \t]*(?:>[ \t]*)*").Value;

		bool Continues(int i, bool inList)
		{
			var next = Line(i)[PrefixOf(i).Length..];
			if (next.Trim().Length == 0 || next[0] == '|' || Fence.IsMatch(next) || HeadingLine.IsMatch(next) || next.StartsWith(":::", StringComparison.Ordinal)
				|| next.StartsWith("<!--", StringComparison.Ordinal) || Definition.IsMatch(next)) return false;
			return ItemMarker.Match(next) is not { Success: true } marker || !inList && marker.Groups["number"].Success && marker.Groups["number"].Value != "1";
		}

		static int Width(string prefix) => prefix.Replace("\t", "    ").Length;
	}

	/// <summary>One line, except where a line break counts: after two spaces or a backslash, and before a picture of its own.</summary>
	static string Joined(List<string> parts)
	{
		var result = new StringBuilder();
		for (var i = 0; i < parts.Count; i++) {
			var isHard = parts[i].EndsWith("  ", StringComparison.Ordinal) || parts[i].EndsWith('\\');
			var last = i == parts.Count - 1;
			result.Append(isHard && !last ? parts[i] : parts[i].TrimEnd());
			if (!last) result.Append(isHard || parts[i + 1].StartsWith("![", StringComparison.Ordinal) ? '\n' : ' ');
		}
		return result.ToString();
	}

	void Add(MarkdownKind kind, string shape, string path, bool isFixed, string content, string lines, int start, int length, string indent, char quote = '\0')
		=> blocks.Add(new MarkdownBlock(kind, shape, path, isFixed, content, lines, start, length, indent, NoWords.Replace(content, "").Any(c => char.IsLetter(c) || ",.;:()".Contains(c)), quote));

	/// <summary>The simple values of YAML: names, lists of names, and texts of one line.</summary>
	void ReadFrontMatter(List<(int Start, int End)> lines)
	{
		var names = new List<(int Indent, string Name, bool InList)>();
		foreach (var (start, end) in lines) {
			var line = text[start..end];
			if (Value.Match(line) is not { Success: true } match) continue;
			var isItem = match.Groups["item"].Success;
			var indent = match.Groups["indent"].Length + match.Groups["item"].Length;
			while (names.Count > 0 && names[^1].Indent >= indent) names.RemoveAt(names.Count - 1);
			// The list may stand at the same indent as its name.
			var inList = isItem || names.Count > 0 && names[^1].InList;
			if (isItem && names.Count > 0) names[^1] = names[^1] with { InList = true };
			var key = match.Groups["key"].Value;
			var value = match.Groups["value"];
			var path = string.Concat(names.Select(n => n.Name + ".")) + key;
			names.Add((indent, key, inList));
			if (value.Length == 0 || !TranslatedValues.Contains(key) || value.Value is "true" or "false" || "|>[{&*!".Contains(value.Value[0])) continue;
			var quote = value.Length > 1 && value.Value[0] is '\'' or '"' && value.Value[^1] == value.Value[0] ? value.Value[0] : '\0';
			var content = quote == '\0' ? value.Value : value.Value[1..^1];
			content = quote == '\'' ? content.Replace("''", "'") : quote == '"' ? content.Replace("\\\"", "\"").Replace("\\\\", "\\") : content;
			Add(MarkdownKind.FrontMatter, path, path, !inList, content, content, start + value.Index, value.Length, "", quote);
		}
	}

	static string Quoted(string value, char quote)
	{
		value = value.Replace("\r", "").Replace('\n', ' ');
		if (quote == '\0' && (value.Contains(": ", StringComparison.Ordinal) || value.Contains(" #", StringComparison.Ordinal) || value.EndsWith(':') || value.Length > 0 && "'\"[]{}>|*&!%@`#,?-".Contains(value[0]))) quote = '\'';
		return quote switch {
			'\'' => "'" + value.Replace("'", "''") + "'",
			'"' => "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"",
			_ => value
		};
	}

	/// <summary>The address that a heading without one of its own gets.</summary>
	static string SlugOf(string heading)
	{
		var words = Regex.Replace(NoWords.Replace(heading, m => m.Value[0] == '`' ? m.Value.Trim('`') : ""), @"[^\p{L}\p{N}]+", "-").Trim('-');
		return words.Length == 0 ? "section" : words.ToLowerInvariant();
	}

	/// <summary>The page with other texts.</summary>
	/// <param name="translationOf">The translation of a block, or null to keep its text.</param>
	/// <param name="linkOf">Gives the target of a link as it has to be in the written page; null leaves them.</param>
	/// <param name="existing">The page that is there: a part between <c>&lt;!-- name: --&gt;</c> and <c>&lt;!-- /name --&gt;</c> belongs to another tool and stays as it is there.</param>
	public string Write(Func<MarkdownBlock, string?> translationOf, Func<string, string>? linkOf = null, MarkdownPage? existing = null)
	{
		var newLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
		var edits = new List<(int Start, int Length, string Text)>();
		foreach (var block in blocks) {
			if (!block.IsTranslated || translationOf(block) is not { Length: > 0 } translation) continue;
			var lines = translation.Replace("\r\n", "\n");
			// A page line cannot hold a text of several lines there.
			if (block.Kind is MarkdownKind.Heading or MarkdownKind.TableRow or MarkdownKind.ContainerTitle) lines = lines.Replace('\n', ' ');
			edits.Add((block.Start, block.Length, block.Kind == MarkdownKind.FrontMatter ? Quoted(lines, block.Quote) : lines.Replace("\n", newLine + block.Indent)));
		}
		foreach (var (name, start, length) in regions)
			if (existing?.regions.FirstOrDefault(r => r.Name == name) is { Length: > 0 } other) edits.Add((start, length, existing.text.Substring(other.Start, other.Length)));
		var result = new StringBuilder();
		var end = 0;
		foreach (var (start, length, replacement) in edits.OrderBy(e => e.Start)) {
			result.Append(text, end, start - end).Append(replacement);
			end = start + length;
		}
		var written = result.Append(text, end, text.Length - end).ToString();
		return linkOf == null ? written : WithLinks(written, linkOf);
	}

	static readonly Regex InlineLink = new(@"(?<=\]\()[^()\s]+(?=[\s)])|(?<=^\[[^\]]+\]:[ \t]*)\S+|(?<=<(?:a|img)\b[^>]*\b(?:href|src)="")[^""]+(?="")", RegexOptions.Multiline);
	static readonly Regex FrontMatterLink = new(@"(?<=^[ \t-]*link:[ \t]*)[^\s'""]+(?=[ \t\r]*$)", RegexOptions.Multiline);
	static readonly Regex Code = new(@"^(?<p>[ \t>]*(?:[-*+]|\d+[.)])?[ \t]*)(?<f>`{3,}|~{3,})[^\n]*\n[\s\S]*?^[ \t>]*\k<f>[^\n]*$|(?<t>`+)(?!`)[^\n]+?(?<!`)\k<t>(?!`)", RegexOptions.Multiline);

	/// <summary>A page or one of its texts with other link targets; those in code stay.</summary>
	internal static string WithLinks(string page, Func<string, string> linkOf)
	{
		var body = 0;
		var result = new StringBuilder();
		if (Regex.Match(page, @"\A---\r?\n[\s\S]*?^---\r?$", RegexOptions.Multiline) is { Success: true } front) {
			result.Append(FrontMatterLink.Replace(front.Value, m => linkOf(m.Value)));
			body = front.Length;
		}
		foreach (Match code in Code.Matches(page, body)) {
			result.Append(InlineLink.Replace(page[body..code.Index], m => linkOf(m.Value))).Append(code.Value);
			body = code.Index + code.Length;
		}
		return result.Append(InlineLink.Replace(page[body..], m => linkOf(m.Value))).ToString();
	}

	/// <summary>The code and the link targets of a text, which a translation has to have too.</summary>
	public static IReadOnlyList<string> FixedPartsOf(string text)
	{
		var parts = new List<string>();
		var rest = Regex.Replace(text, @"(`+)(?!`)(.+?)(?<!`)\1(?!`)", m => { parts.Add(m.Value); return "`"; }, RegexOptions.Singleline);
		parts.AddRange(InlineLink.Matches(rest).Select(m => m.Value));
		return parts;
	}
}
