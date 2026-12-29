using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace LeXtudio.Translation;

/// <summary>
/// Gives the texts of a page their keys. A page has none, so a key is made once and then found again in the XLIFF files: by the
/// anchor of a heading, by the same text, and at last by a similar text at the same place. A changed text keeps its key and so its
/// translation, which is then to be checked; one that was only moved keeps it as it is.
/// </summary>
public static class MarkdownKeys
{
	/// <summary>How much of two texts has to be the same for one to be the other one changed.</summary>
	const double Likeness = 0.5;

	/// <param name="known">The keys and texts of the last time. A key may be there several times, from files that are not equally new.</param>
	/// <returns>A key for each of the page's blocks, in their order.</returns>
	public static IReadOnlyList<string> Assign(MarkdownPage page, IEnumerable<(string Key, string Text)> known)
	{
		var blocks = page.Blocks;
		var keys = new string?[blocks.Count];
		var old = known.Distinct().ToList();
		var taken = old.Select(o => o.Key).ToHashSet(StringComparer.Ordinal);
		var free = old.GroupBy(o => o.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Select(o => o.Text).ToList(), StringComparer.Ordinal);
		var order = old.Select(o => o.Key).Distinct(StringComparer.Ordinal).ToList();

		// What has a name of its own.
		for (var i = 0; i < blocks.Count; i++)
			if (blocks[i].IsFixed && free.Remove(OwnName(blocks[i]))) keys[i] = OwnName(blocks[i]);
		MatchSame(Headings(), _ => "#");
		MatchLike(Headings(), _ => "#");
		for (var i = 0; i < blocks.Count; i++) if (keys[i] == null && blocks[i].IsFixed) keys[i] = New(OwnName(blocks[i]));

		// The section is that of the heading's key, so that an anchor that changed takes its texts along.
		var sections = new string[blocks.Count];
		var section = MarkdownPage.Top;
		for (var i = 0; i < blocks.Count; i++) {
			if (blocks[i].Kind == MarkdownKind.Heading) section = keys[i]![1..];
			sections[i] = blocks[i].Kind == MarkdownKind.FrontMatter ? blocks[i].Path : section;
		}
		MatchSame(Others(), i => sections[i]);
		MatchSame(Others().Where(i => blocks[i].Kind != MarkdownKind.FrontMatter), _ => null);
		MatchLike(Others(), i => sections[i]);
		foreach (var i in Others().ToList()) keys[i] = New(sections[i] + "/" + TranslationReviews.Hash(blocks[i].Text));
		return keys!;

		IEnumerable<int> Headings() => Enumerable.Range(0, blocks.Count).Where(i => keys[i] == null && blocks[i].Kind == MarkdownKind.Heading);
		IEnumerable<int> Others() => Enumerable.Range(0, blocks.Count).Where(i => keys[i] == null && !blocks[i].IsFixed);

		string New(string key)
		{
			var unique = key;
			for (var n = 2; !taken.Add(unique); n++) unique = key + "-" + n;
			return unique;
		}

		void MatchSame(IEnumerable<int> which, Func<int, string?> sectionOf)
		{
			foreach (var i in which.ToList()) {
				var wanted = sectionOf(i);
				if (order.FirstOrDefault(k => free.TryGetValue(k, out var texts) && texts.Contains(blocks[i].Text) && (wanted == null ? k.IndexOf('/') > 0 && k[0] != '#' : SectionOf(k) == wanted)) is not { } key) continue;
				free.Remove(key);
				keys[i] = key;
			}
		}

		// The best way to lay the new texts of a section over its old ones without changing their order.
		void MatchLike(IEnumerable<int> which, Func<int, string> sectionOf)
		{
			foreach (var group in which.GroupBy(sectionOf).ToList()) {
				var texts = group.ToList();
				var candidates = order.Where(k => free.ContainsKey(k) && SectionOf(k) == group.Key).ToList();
				if (candidates.Count == 0) continue;
				var words = candidates.Select(k => free[k].Select(WordsOf).ToList()).ToList();
				var best = new double[texts.Count + 1, candidates.Count + 1];
				var like = new double[texts.Count, candidates.Count];
				for (var i = texts.Count - 1; i >= 0; i--) {
					var own = WordsOf(blocks[texts[i]].Text);
					for (var j = candidates.Count - 1; j >= 0; j--) {
						like[i, j] = words[j].Max(w => LikenessOf(own, w));
						best[i, j] = Math.Max(best[i + 1, j], best[i, j + 1]);
						if (like[i, j] >= Likeness) best[i, j] = Math.Max(best[i, j], like[i, j] + best[i + 1, j + 1]);
					}
				}
				for (int i = 0, j = 0; i < texts.Count && j < candidates.Count;) {
					if (like[i, j] >= Likeness && best[i, j] == like[i, j] + best[i + 1, j + 1]) {
						free.Remove(candidates[j]);
						keys[texts[i++]] = candidates[j++];
					} else if (best[i, j] == best[i + 1, j]) i++;
					else j++;
				}
			}
		}
	}

	static string OwnName(MarkdownBlock block) => block.Kind == MarkdownKind.Heading ? "#" + block.Path : block.Path;

	/// <summary>"#" for the key of a heading, the anchor of the heading for that of a text below it.</summary>
	static string SectionOf(string key) => key.StartsWith('#') ? "#" : key.LastIndexOf('/') is >= 0 and var slash ? key[..slash] : key;

	static readonly Regex Word = new(@"[\p{L}\p{N}]+", RegexOptions.Compiled);
	internal static Dictionary<string, int> WordsOf(string text) => Word.Matches(text).GroupBy(m => m.Value, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

	internal static double LikenessOf(Dictionary<string, int> a, Dictionary<string, int> b)
	{
		var total = a.Values.Sum() + b.Values.Sum();
		return total == 0 ? 0 : 2.0 * a.Sum(w => Math.Min(w.Value, b.GetValueOrDefault(w.Key))) / total;
	}
}
