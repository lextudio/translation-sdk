using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace LeXtudio.Translation;

/// <summary>A Markdown page: its texts by the keys of <see cref="MarkdownKeys"/>. The translated page is only written, never read.</summary>
public sealed class MarkdownFormat : ResourceFormat
{
	readonly string neutral;
	readonly MarkdownPage page;
	readonly IReadOnlyList<string> keys;

	/// <param name="keys">A key for each block of the page.</param>
	public MarkdownFormat(string neutral, IReadOnlyList<string> keys, string? culture, TranslationReviews? reviews) : base(neutral, culture, reviews)
	{
		this.neutral = neutral;
		this.keys = keys;
		page = new MarkdownPage(neutral);
	}

	public override bool SupportsComments => false;
	internal MarkdownPage Page => page;
	internal IReadOnlyList<string> Keys => keys;


	protected override IEnumerable<(string Name, string Value, string Comment)> Read(string text)
		=> ReferenceEquals(text, neutral) ? page.Blocks.Select((b, i) => (Name: keys[i], b.Text, Kind: NameOf(b.Kind), b.IsTranslated)).Where(b => b.IsTranslated).Select(b => (b.Name, b.Text, b.Kind)) : [];

	static string NameOf(MarkdownKind kind) => kind switch {
		MarkdownKind.FrontMatter => "Front matter", MarkdownKind.ListItem => "List item", MarkdownKind.TableRow => "Table row", MarkdownKind.ContainerTitle => "Title of a box", _ => kind.ToString()
	};

	public override string Write(PoCatalog catalog, string originalText) => Write(catalog, null, null);

	/// <summary>The page with the translations.</summary>
	/// <param name="linkOf">How a link target is written; see <see cref="MarkdownPage.Write"/>.</param>
	/// <param name="existing">The page that is already there.</param>
	public string Write(PoCatalog catalog, Func<string, string>? linkOf, string? existing)
	{
		var texts = catalog.Entries.Where(e => !e.Obsolete && e.MsgStr.Length > 0).ToDictionary(e => e.Context!, e => e.MsgStr, StringComparer.Ordinal);
		var keyOf = new Dictionary<MarkdownBlock, string>(ReferenceEqualityComparer.Instance);
		for (var i = 0; i < keys.Count; i++) keyOf[page.Blocks[i]] = keys[i];
		return page.Write(b => texts.GetValueOrDefault(keyOf[b]), linkOf, existing == null ? null : new MarkdownPage(existing));
	}

	/// <summary>Code and links that only one of the texts has, and what is wrong with the form of a table row.</summary>
	public override IReadOnlyList<TranslationProblem> Check(PoEntry entry)
	{
		var problems = new List<TranslationProblem>();
		if (entry.MsgStr.Length == 0) return problems;
		if (entry.MsgStr.Contains('\uFFFD')) problems.Add(new TranslationProblem(TranslationProblemKind.Damaged));
		var expected = MarkdownPage.FixedPartsOf(entry.MsgId);
		var actual = MarkdownPage.FixedPartsOf(entry.MsgStr);
		Report(TranslationProblemKind.UnknownPlaceholder, actual.Except(expected, StringComparer.Ordinal));
		Report(TranslationProblemKind.MissingPlaceholder, expected.Except(actual, StringComparer.Ordinal));
		if (entry.MsgId.StartsWith('|') && Cells(entry.MsgId) != Cells(entry.MsgStr)) problems.Add(new TranslationProblem(TranslationProblemKind.BrokenPlaceholder, "|"));
		return problems;

		void Report(TranslationProblemKind kind, IEnumerable<string> parts)
		{
			var names = string.Join(" ", parts);
			if (names.Length > 0) problems.Add(new TranslationProblem(kind, names));
		}
		static int Cells(string row) => row.Replace("\\|", "").Count(c => c == '|');
	}
}

/// <summary>Finds the texts of a page in a translated page that was made by hand.</summary>
public static class MarkdownImport
{
	/// <summary>
	/// The translations of the page's blocks. Pages with the same structure go text by text, else each section that has the same
	/// structure in both.
	/// </summary>
	/// <param name="skipped">The anchors of the sections that are not the same, each with the first place that differs.</param>
	public static IReadOnlyDictionary<MarkdownBlock, string> Match(MarkdownPage page, MarkdownPage translated, ICollection<string> skipped)
	{
		var result = new Dictionary<MarkdownBlock, string>(ReferenceEqualityComparer.Instance);
		if (Take(page.Blocks, translated.Blocks)) return result;
		var own = Sections(page);
		var others = Sections(translated);
		var byPlace = own.Select(s => s.Blocks[0].Shape).SequenceEqual(others.Select(s => s.Blocks[0].Shape), StringComparer.Ordinal);
		for (var i = 0; i < own.Count; i++) {
			var other = byPlace ? others[i] : others.FirstOrDefault(s => s.Anchor == own[i].Anchor);
			if (other.Blocks != null && Take(own[i].Blocks, other.Blocks)) continue;
			skipped.Add(own[i].Anchor + ": " + (other.Blocks == null ? "the page has no such section" : Difference(own[i].Blocks, other.Blocks)));
			// The heading is the same section all the same.
			if (other.Blocks != null) Take(own[i].Blocks.Take(1).ToList(), other.Blocks.Take(1).ToList());
		}
		return result;

		bool Take(IReadOnlyList<MarkdownBlock> blocks, IReadOnlyList<MarkdownBlock> translations)
		{
			if (!blocks.Select(b => b.Shape).SequenceEqual(translations.Select(b => b.Shape), StringComparer.Ordinal)) return false;
			for (var i = 0; i < blocks.Count; i++) result[blocks[i]] = translations[i].Lines;
			return true;
		}

		static string Difference(List<MarkdownBlock> blocks, List<MarkdownBlock> translations)
		{
			var i = 0;
			while (i < blocks.Count && i < translations.Count && blocks[i].Shape == translations[i].Shape) i++;
			return $"the source has {At(blocks)}, the page has {At(translations)}";

			string At(List<MarkdownBlock> list) => i >= list.Count ? "nothing more" : $"{list[i].Kind} \"{(list[i].Text.Length > 60 ? list[i].Text[..60] + "…" : list[i].Text).Replace('\n', ' ')}\"";
		}

		static List<(string Anchor, List<MarkdownBlock> Blocks)> Sections(MarkdownPage page)
		{
			var sections = new List<(string Anchor, List<MarkdownBlock> Blocks)>();
			foreach (var block in page.Blocks) {
				var anchor = block.Kind == MarkdownKind.Heading ? block.Path : block.Kind == MarkdownKind.FrontMatter ? "front matter" : null;
				if (sections.Count == 0 || block.Kind == MarkdownKind.Heading || sections[^1].Anchor == "front matter" && anchor == null) sections.Add((anchor ?? MarkdownPage.Top, new()));
				sections[^1].Blocks.Add(block);
			}
			return sections;
		}
	}
}
