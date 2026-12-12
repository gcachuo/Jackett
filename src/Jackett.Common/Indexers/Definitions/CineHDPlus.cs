using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using Jackett.Common.Helpers;
using Jackett.Common.Indexers.Definitions.Abstract;
using Jackett.Common.Models;
using Jackett.Common.Models.IndexerConfig;
using Jackett.Common.Services.Interfaces;
using Jackett.Common.Utils;
using Jackett.Common.Utils.Clients;
using Newtonsoft.Json.Linq;
using NLog;

namespace Jackett.Common.Indexers.Definitions
{
    [ExcludeFromCodeCoverage]
    public class CineHDPlus : IndexerBase
    {
        public override string Id => "cinehdplus";
        public override string Name => "CineHDPlus";
        public override string Description => "CineHDPlus is a PUBLIC tracker for Latino/Castilian series and movies. Resolves the multi-hop link anonymizer and emits Streamtape and VOE mirrors.";
        public override string SiteLink { get; protected set; } = "https://cinehdplus.org/";
        public override string Language => "es-419";
        public override string Type => "public";

        private const int MaxPostsPerSearch = 4;
        private const int MaxResolveRequests = 8;
        private const int MaxParallelPosts = 2;
        private const int MaxParallelMirrors = 2;

        private static readonly Regex _SearchEpisodeRegex = new Regex(@"(?:^|[\s._\-:]+)[sS](\d{1,2})[xXeE](\d{1,3})", RegexOptions.Compiled);
        private static readonly Regex _SlugEpisodeRegex = new Regex(@"-(\d+)x(\d+)/?$", RegexOptions.Compiled);
        private static readonly Regex _AnchorEpisodeRegex = new Regex(@"\bE0*(\d{1,3})\b", RegexOptions.Compiled);
        private static readonly Regex _LinkVarRegex = new Regex(@"\blink\s*=\s*'([A-Za-z0-9+/=]{16,})'", RegexOptions.Compiled);
        private static readonly Regex _HParamRegex = new Regex(@"[?&]h=([^&]+)", RegexOptions.Compiled);
        private static readonly Regex _OgYearRegex = new Regex(@"\((19|20)\d{2}\)", RegexOptions.Compiled);

        // Spec declarativa por familia de hoster: el valor de data-domain del
        // sitio se mapea a la spec; los hosts finales son configurables por env
        // (los dominios rotan) con defaults = dominios observados. La forma de
        // URL (path/strict) es intrinseca del hoster y vive en la spec.
        private sealed record HosterSpec
        {
            public string Domain { get; }
            public string Tag { get; }
            public IReadOnlyCollection<string> Hosts { get; }
            public Regex PathRegex { get; }
            public bool Strict { get; }

            public HosterSpec(string domain, string tag, string envVar, string defaultHosts,
                              Regex pathRegex = null, bool strict = false)
            {
                Domain = domain;
                Tag = tag;
                PathRegex = pathRegex;
                Strict = strict;
                var csv = Environment.GetEnvironmentVariable(envVar);
                Hosts = new HashSet<string>(
                    (string.IsNullOrWhiteSpace(csv) ? defaultHosts : csv)
                        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                    StringComparer.OrdinalIgnoreCase);
            }

            public bool IsMatch(Uri uri) =>
                uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) &&
                Hosts.Contains(uri.Host) &&
                string.IsNullOrEmpty(uri.UserInfo) &&
                (uri.IsDefaultPort || uri.Port == 443) &&
                (!Strict ||
                 (string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment))) &&
                (PathRegex == null || PathRegex.IsMatch(uri.AbsolutePath));
        }

        private static readonly HosterSpec[] _Hosters =
        {
            new HosterSpec("voe", "VOE", "CINEHDPLUS_VOE_HOSTS", "voe.sx",
                           new Regex(@"^/e/[a-z0-9]{12}/?$", RegexOptions.Compiled), strict: true),
            new HosterSpec("streamtape", "STREAMTAPE", "CINEHDPLUS_STREAMTAPE_HOSTS",
                           "streamtape.com")
        };

        private record SearchCard(string Url, string Title, bool IsMovie);

        private record PostForm(Uri Action, List<KeyValuePair<string, string>> Fields);

        public override TorznabCapabilities TorznabCaps => SetCapabilities();

        private TorznabCapabilities SetCapabilities()
        {
            var caps = new TorznabCapabilities
            {
                LimitsDefault = 100,
                LimitsMax = 100,
                TvSearchParams = new List<TvSearchParam> { TvSearchParam.Q, TvSearchParam.Season, TvSearchParam.Ep },
                MovieSearchParams = new List<MovieSearchParam> { MovieSearchParam.Q },
                SupportsRawSearch = true
            };
            caps.Categories.AddCategoryMapping(1, TorznabCatType.TV);
            caps.Categories.AddCategoryMapping(2, TorznabCatType.Movies);
            return caps;
        }

        public CineHDPlus(IIndexerConfigurationService configService, WebClient wc, Logger l,
                          IProtectionService ps, ICacheService cs)
            : base(configService: configService,
                   client: wc,
                   logger: l,
                   p: ps,
                   cacheService: cs,
                   configData: new ConfigurationData())
        {
        }

        public override async Task<IndexerConfigurationStatus> ApplyConfiguration(JToken configJson)
        {
            LoadValuesFromJson(configJson);

            var releases = await PerformQuery(new TorznabQuery { SearchTerm = "Garfield", Season = 1, Episode = "1" });
            await ConfigureIfOK(string.Empty, releases.Any(),
                                () => throw new("Could not find release from this URL"));

            return IndexerConfigurationStatus.Completed;
        }

        protected override async Task<IEnumerable<ReleaseInfo>> PerformQuery(TorznabQuery query)
        {
            var releases = new List<ReleaseInfo>();
            var searchTerm = StripSearchSuffixes(query.GetQueryString());
            if (string.IsNullOrWhiteSpace(searchTerm))
                return releases;

            var wantedEpisodes = ParseEpisodes(query.Episode);
            if (query.IsTVSearch && (query.Season == null || wantedEpisodes.Count == 0))
                return releases;

            var searchUrl = SiteLink + "search/" + Uri.EscapeDataString(searchTerm) + "/";
            var searchResult = await RequestWithCookiesAsync(searchUrl, referer: SiteLink);
            var doc = new HtmlParser().ParseDocument(searchResult.ContentString);
            var cards = ParseSearchCards(doc, searchTerm, query.IsTVSearch)
                        .Take(MaxPostsPerSearch)
                        .ToList();
            if (cards.Count == 0)
                return releases;

            var semaphore = new SemaphoreSlim(MaxParallelPosts);
            var tasks = cards.Select(async card =>
            {
                await semaphore.WaitAsync();
                try
                {
                    if (card.IsMovie)
                        return await ProcessMovieAsync(card);
                    return await ProcessSeriesAsync(card, query.Season, wantedEpisodes);
                }
                catch (Exception e)
                {
                    OnParseError($"Error processing post {card.Url}: {e.Message}", e);
                    return new List<ReleaseInfo>();
                }
                finally
                {
                    semaphore.Release();
                }
            }).ToList();

            var perPost = await Task.WhenAll(tasks);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var release in perPost.SelectMany(r => r))
            {
                if (seen.Add(release.MagnetUri.AbsoluteUri))
                    releases.Add(release);
            }
            return releases;
        }

        private static string StripSearchSuffixes(string searchTerm)
        {
            var term = _SearchEpisodeRegex.Replace(searchTerm ?? string.Empty, " ");
            term = Regex.Replace(term, @"\b(19|20)\d{2}\b", " ");
            term = Regex.Replace(term, @"\s+", " ").Trim();
            return term;
        }

        private static List<int> ParseEpisodes(string episode)
        {
            var episodes = new List<int>();
            foreach (var part in (episode ?? string.Empty).Split(','))
            {
                if (int.TryParse(part.Trim(), out var n) && n >= 0)
                    episodes.Add(n);
            }
            return episodes.Distinct().ToList();
        }

        private static string NormalizeTitle(string title)
        {
            var decomposed = (title ?? string.Empty).Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(decomposed.Length);
            foreach (var c in decomposed)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                    continue;
                sb.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ');
            }
            return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
        }

        private IEnumerable<SearchCard> ParseSearchCards(IDocument doc, string searchTerm, bool tvQuery)
        {
            var normalized = NormalizeTitle(searchTerm);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var anchor in doc.QuerySelectorAll("a[aria-label]"))
            {
                var href = anchor.GetAttribute("href");
                if (string.IsNullOrWhiteSpace(href))
                    continue;
                var isMovie = href.Contains("/pelicula-");
                var isSeries = href.Contains("/series-tv-") || href.Contains("/episodio-");
                if (!isMovie && !isSeries)
                    continue;
                if (tvQuery ? isMovie : !isMovie)
                    continue;
                var title = anchor.GetAttribute("aria-label")?.Trim();
                if (string.IsNullOrWhiteSpace(title) || title.Length < 3)
                    continue;
                if (NormalizeTitle(title) != normalized)
                    continue;
                var url = new Uri(new Uri(SiteLink), href).AbsoluteUri;
                if (seen.Add(url))
                    yield return new SearchCard(url, title, isMovie);
            }
        }

        private async Task<List<ReleaseInfo>> ProcessMovieAsync(SearchCard card)
        {
            var releases = new List<ReleaseInfo>();
            var postResult = await RequestWithCookiesAsync(card.Url, referer: SiteLink);
            var doc = new HtmlParser().ParseDocument(postResult.ContentString);
            var year = ExtractYear(doc);
            if (year == null)
                return releases;
            releases.AddRange(await ResolvePageMirrorsAsync(doc, card.Url, card.Url,
                (lang, hoster) => $"{card.Title} ({year}) HD{lang} {hoster}-CineHDPlus",
                TorznabCatType.Movies.ID));
            return releases;
        }

        private async Task<List<ReleaseInfo>> ProcessSeriesAsync(SearchCard card, int? season, List<int> wantedEpisodes)
        {
            var releases = new List<ReleaseInfo>();
            if (season == null || wantedEpisodes.Count == 0)
                return releases;
            var postResult = await RequestWithCookiesAsync(card.Url, referer: SiteLink);
            var doc = new HtmlParser().ParseDocument(postResult.ContentString);
            var year = ExtractYear(doc);
            if (year == null)
                return releases;

            var pane = doc.QuerySelector($"#season-content-{season.Value}") ??
                       (season.Value == 1 ? doc.DocumentElement : null);
            if (pane == null)
                return releases;

            var episodeLinks = new List<(Uri Url, int Episode)>();
            foreach (var anchor in pane.QuerySelectorAll("a[href*='/episodio-']"))
            {
                var href = anchor.GetAttribute("href");
                if (string.IsNullOrWhiteSpace(href))
                    continue;
                var slugMatch = _SlugEpisodeRegex.Match(href);
                int ep;
                int se;
                if (slugMatch.Success)
                {
                    se = int.Parse(slugMatch.Groups[1].Value);
                    ep = int.Parse(slugMatch.Groups[2].Value);
                }
                else
                {
                    var textMatch = _AnchorEpisodeRegex.Match(anchor.TextContent ?? string.Empty);
                    if (!textMatch.Success)
                        continue;
                    se = season.Value;
                    ep = int.Parse(textMatch.Groups[1].Value);
                }
                if (se != season.Value || !wantedEpisodes.Contains(ep))
                    continue;
                episodeLinks.Add((new Uri(new Uri(SiteLink), href), ep));
            }

            foreach (var (episodeUrl, episode) in episodeLinks.DistinctBy(e => e.Url).Take(4))
            {
                var epResult = await RequestWithCookiesAsync(episodeUrl.AbsoluteUri, referer: card.Url);
                var epDoc = new HtmlParser().ParseDocument(epResult.ContentString);
                var seasonEp = $"S{season.Value:D2}E{episode:D2}";
                releases.AddRange(await ResolvePageMirrorsAsync(epDoc, card.Url, episodeUrl.AbsoluteUri,
                    (lang, hoster) => $"{card.Title} ({year}) {seasonEp} HD{lang} {hoster}-CineHDPlus",
                    TorznabCatType.TV.ID));
            }
            return releases;
        }

        private async Task<List<ReleaseInfo>> ResolvePageMirrorsAsync(IDocument doc, string detailsUrl,
            string referer, Func<string, string, string> titleBuilder, int categoryId)
        {
            var buttons = doc.QuerySelectorAll("button[data-type='server'][data-domain][data-url]")
                             .Select(b => new { Button = b, Priority = MirrorPriority(b.GetAttribute("data-domain")) })
                             .Where(x => x.Priority != null &&
                                         _HParamRegex.IsMatch(x.Button.GetAttribute("data-url") ?? string.Empty))
                             .OrderBy(x => x.Priority.Value)
                             .Take(MaxParallelMirrors)
                             .Select(x => x.Button)
                             .ToList();
            var semaphore = new SemaphoreSlim(MaxParallelMirrors);
            var tasks = buttons.Select(async button =>
            {
                await semaphore.WaitAsync();
                try
                {
                    var audio = MapLanguage(button.GetAttribute("data-lang"));
                    var langTag = audio != null ? $" {audio}" : string.Empty;
                    var playerUrl = button.GetAttribute("data-url");
                    var final = await ResolvePlayerAsync(playerUrl, referer);
                    if (final == null)
                        return null;
                    return new ReleaseInfo
                    {
                        Title = titleBuilder(langTag, HosterTag(new Uri(final))),
                        // Link left null: the torznab feed proxies Link to /dl/; MagnetUri emits the raw hoster URL.
                        Details = new Uri(detailsUrl),
                        Guid = new Uri(final),
                        MagnetUri = new Uri(final),
                        Category = new List<int> { categoryId },
                        Size = 1.Gigabytes(), // nominal: Jackett discards null-size releases; real size unknown (hoster link)
                        Seeders = 1,
                        Peers = 1,
                        DownloadVolumeFactor = 0,
                        UploadVolumeFactor = 1
                    };
                }
                catch (Exception e)
                {
                    logger.Debug($"{Name} mirror resolution failed: {e.Message}");
                    return null;
                }
                finally
                {
                    semaphore.Release();
                }
            }).ToList();

            var results = await Task.WhenAll(tasks);
            return results.Where(r => r != null).ToList();
        }

        private static int? MirrorPriority(string domain)
        {
            var idx = Array.FindIndex(_Hosters,
                h => h.Domain.Equals(domain ?? string.Empty, StringComparison.OrdinalIgnoreCase));
            return idx < 0 ? (int?)null : idx;
        }

        private static string HosterTag(Uri uri) =>
            _Hosters.FirstOrDefault(h => h.IsMatch(uri))?.Tag ?? "HOSTER";

        private static string MapLanguage(string dataLang)
        {
            if (string.IsNullOrWhiteSpace(dataLang))
                return null;
            if (dataLang.Contains("Latino"))
                return "Latino";
            if (dataLang.Contains("España") || dataLang.Contains("Castellano"))
                return "Castellano";
            return null;
        }

        private int? ExtractYear(IDocument doc)
        {
            foreach (var meta in doc.QuerySelectorAll("meta[property='og:title']"))
            {
                var content = meta.GetAttribute("content") ?? string.Empty;
                var match = _OgYearRegex.Match(content);
                if (match.Success && int.TryParse(match.Groups[0].Value.Trim('(', ')'), out var year))
                    return year;
            }
            return null;
        }

        private async Task<string> ResolvePlayerAsync(string playerUrl, string referer)
        {
            var hMatch = _HParamRegex.Match(playerUrl ?? string.Empty);
            if (!hMatch.Success)
                return null;
            var current = new Uri("https://api.cinehdplus.org/ir/goto.php?h=" + Uri.EscapeDataString(hMatch.Groups[1].Value));
            WebResult response = null;
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < MaxResolveRequests; i++)
            {
                if (response == null)
                {
                    if (!IsAllowedResolveUrl(current) || !visited.Add(current.AbsoluteUri))
                        return null;
                    response = await RequestWithCookiesAsync(current.AbsoluteUri, referer: referer);
                    referer = current.AbsoluteUri;
                }
                else if (response.IsRedirect)
                {
                    var location = response.RedirectingTo;
                    response = null;
                    if (string.IsNullOrWhiteSpace(location))
                        return null;
                    current = new Uri(current, location.Trim());
                }
                else
                {
                    var html = response.ContentString ?? string.Empty;
                    var linkMatch = _LinkVarRegex.Match(html);
                    if (linkMatch.Success)
                        return TryDecodeFinalLink(linkMatch.Groups[1].Value);
                    var form = ParseForm(html, current);
                    if (form == null)
                        return null;
                    if (!IsAllowedResolveUrl(form.Action) || !visited.Add(form.Action.AbsoluteUri))
                        return null;
                    try
                    {
                        response = await RequestWithCookiesAsync(form.Action.AbsoluteUri, cookieOverride: null,
                                                                 method: RequestType.POST, referer: referer,
                                                                 data: form.Fields);
                    }
                    catch (Exception e)
                    {
                        logger.Debug($"{Name} anonymizer POST failed: {e.Message}");
                        return null;
                    }
                    referer = current.AbsoluteUri;
                    current = form.Action;
                }
            }
            return null;
        }

        private static PostForm ParseForm(string html, Uri baseUri)
        {
            var doc = new HtmlParser().ParseDocument(html);
            var form = doc.QuerySelector("form");
            if (form == null)
                return null;
            var method = form.GetAttribute("method");
            if (!string.IsNullOrWhiteSpace(method) &&
                !method.Equals("post", StringComparison.OrdinalIgnoreCase))
                return null;
            var action = form.GetAttribute("action");
            if (string.IsNullOrWhiteSpace(action) ||
                !Uri.TryCreate(baseUri, action, out var actionUri))
                return null;
            var fields = new List<KeyValuePair<string, string>>();
            foreach (var input in form.QuerySelectorAll("input[name]"))
            {
                var name = input.GetAttribute("name");
                if (!string.IsNullOrWhiteSpace(name))
                    fields.Add(new KeyValuePair<string, string>(name, input.GetAttribute("value") ?? string.Empty));
            }
            return new PostForm(actionUri, fields);
        }

        private static bool IsAllowedResolveUrl(Uri uri)
        {
            if (!uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) || !string.IsNullOrEmpty(uri.UserInfo))
                return false;
            var host = uri.Host.ToLowerInvariant();
            if (host == "api.cinehdplus.org")
                return uri.AbsolutePath.StartsWith("/ir/", StringComparison.OrdinalIgnoreCase);
            if (host == "fotise.com")
                return uri.AbsolutePath == "/";
            return false;
        }

        private string TryDecodeFinalLink(string base64)
        {
            string decoded;
            try
            {
                decoded = Encoding.UTF8.GetString(Convert.FromBase64String(base64));
            }
            catch (FormatException)
            {
                return null;
            }
            if (!Uri.TryCreate(decoded, UriKind.Absolute, out var uri) ||
                !_Hosters.Any(h => h.IsMatch(uri)))
            {
                logger.Debug($"{Name} anonymizer resolved to unsupported hoster");
                return null;
            }
            return uri.AbsoluteUri;
        }
    }
}
