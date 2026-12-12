using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Jackett.Common.Indexers.Definitions;
using Jackett.Common.Models;
using Jackett.Common.Utils.Clients;
using Jackett.Test.TestHelpers;
using NLog;
using NUnit.Framework;
using HttpStatusCode = System.Net.HttpStatusCode;

namespace Jackett.Test.Common.Indexers
{
    [TestFixture]
    public class CineHDPlusTests
    {
        private const string TokenLatino = "TOKENLATINO";
        private const string TokenCastellano = "TOKENCASTELLANO";
        private const string TokenVoe = "TOKENVOE";
        private const string TokenVoe2 = "TOKENVOE2";
        private const string TokenVoeFail = "TOKENVOEFAIL";
        private const string VoeUrlOk = "https://voe.sx/e/abc123def456";
        private const string VoeUrlOk2 = "https://voe.sx/e/bcd234efg567";
        private const string StreamtapeB64Latino = "aHR0cHM6Ly9zdHJlYW10YXBlLmNvbS9lL2FiYzEyMw=="; // https://streamtape.com/e/abc123
        private const string StreamtapeB64Castellano = "aHR0cHM6Ly9zdHJlYW10YXBlLmNvbS9lL2RlZjQ1Ng=="; // https://streamtape.com/e/def456

        private const string SearchHtml = @"
<html><body>
<div class='card'><a href='https://cinehdplus.org/series-tv-284368/garfield/' aria-label='Garfield'>x</a></div>
<div class='card'><a href='https://cinehdplus.org/pelicula-156370/garfield/' aria-label='Garfield'>x</a></div>
<div class='card'><a href='https://cinehdplus.org/pelicula-777777/totoro/' aria-label='Mi Vecino Totoro'>x</a></div>
<div class='card'><a href='https://cinehdplus.org/peliculas/' aria-label=''>x</a></div>
</body></html>";

        private const string SeriesHtml = @"
<html><head>
<meta property='og:title' content='CineHDPlus'>
<meta property='og:title' content='Ver Garfield (2026) Online HD'>
</head><body>
<div id='season-content-1'>
  <a href='https://cinehdplus.org/episodio-284370/garfield-1x1/'>E1</a>
  <a href='https://cinehdplus.org/episodio-284371/garfield-1x10/'>E10</a>
</div>
<div id='season-content-2'>
  <a href='https://cinehdplus.org/episodio-284400/garfield-2x1/'>E1</a>
</div>
</body></html>";

        private const string MovieHtml = @"
<html><head>
<meta property='og:title' content='Ver Garfield (2004) Online HD'>
</head><body>
<button class='player-tab' data-type='server' data-domain='streamtape' data-lang='Español Latino'
  data-url='//api.cinehdplus.org/ir/player.php?h=" + TokenLatino + @"'>LAT</button>
<button class='player-tab' data-type='server' data-domain='streamtape' data-lang='Español España'
  data-url='//api.cinehdplus.org/ir/player.php?h=" + TokenCastellano + @"'>ESP</button>
<button class='player-tab' data-type='server' data-domain='voe' data-lang='Español Latino'
  data-url='//voe.sx/e/zzz'>VOE</button>
</body></html>";

        private const string EpisodeHtml = @"
<html><body>
<button class='player-tab' data-type='server' data-domain='streamtape' data-lang='Español Latino'
  data-url='//api.cinehdplus.org/ir/player.php?h=" + TokenLatino + @"'>LAT</button>
<button class='player-tab' data-type='server' data-domain='streamtape' data-lang='Español España'
  data-url='//api.cinehdplus.org/ir/player.php?h=" + TokenCastellano + @"'>ESP</button>
<button class='player-tab' data-type='server' data-domain='mixdropp' data-lang='Español Latino'
  data-url='//api.cinehdplus.org/ir/player.php?h=TOKENMIX'>MIX</button>
</body></html>";

        private const string Episode10Html = @"
<html><body>
<button class='player-tab' data-type='server' data-domain='streamtape' data-lang='Español Latino'
  data-url='//api.cinehdplus.org/ir/player.php?h=" + TokenLatino + @"'>LAT</button>
</body></html>";

        private const string EpisodeVoeHtml = @"
<html><body>
<button class='player-tab' data-type='server' data-domain='voe' data-lang='Español Latino'
  data-url='//api.cinehdplus.org/ir/player.php?h=" + TokenVoe + @"'>VOE</button>
<button class='player-tab' data-type='server' data-domain='streamtape' data-lang='Español Latino'
  data-url='//api.cinehdplus.org/ir/player.php?h=" + TokenLatino + @"'>LAT</button>
</body></html>";

        private const string EpisodeVoeOnlyHtml = @"
<html><body>
<button class='player-tab' data-type='server' data-domain='voe' data-lang='Español Latino'
  data-url='//api.cinehdplus.org/ir/player.php?h=" + TokenVoe + @"'>VOE</button>
</body></html>";

        private const string EpisodeVoeAfterStreamtapesHtml = @"
<html><body>
<button class='player-tab' data-type='server' data-domain='streamtape' data-lang='Español Latino'
  data-url='//api.cinehdplus.org/ir/player.php?h=" + TokenLatino + @"'>LAT</button>
<button class='player-tab' data-type='server' data-domain='streamtape' data-lang='Español España'
  data-url='//api.cinehdplus.org/ir/player.php?h=" + TokenCastellano + @"'>ESP</button>
<button class='player-tab' data-type='server' data-domain='voe' data-lang='Español Latino'
  data-url='//api.cinehdplus.org/ir/player.php?h=" + TokenVoe + @"'>VOE</button>
</body></html>";

        private const string EpisodeTwoVoeHtml = @"
<html><body>
<button class='player-tab' data-type='server' data-domain='voe' data-lang='Español Latino'
  data-url='//api.cinehdplus.org/ir/player.php?h=" + TokenVoe + @"'>VOE1</button>
<button class='player-tab' data-type='server' data-domain='voe' data-lang='Español Latino'
  data-url='//api.cinehdplus.org/ir/player.php?h=" + TokenVoe2 + @"'>VOE2</button>
<button class='player-tab' data-type='server' data-domain='streamtape' data-lang='Español Latino'
  data-url='//api.cinehdplus.org/ir/player.php?h=" + TokenLatino + @"'>LAT</button>
</body></html>";

        private const string EpisodeVoeFailsHtml = @"
<html><body>
<button class='player-tab' data-type='server' data-domain='voe' data-lang='Español Latino'
  data-url='//api.cinehdplus.org/ir/player.php?h=" + TokenVoeFail + @"'>VOE</button>
<button class='player-tab' data-type='server' data-domain='streamtape' data-lang='Español Latino'
  data-url='//api.cinehdplus.org/ir/player.php?h=" + TokenLatino + @"'>LAT</button>
</body></html>";

        private const string MovieVoeHtml = @"
<html><head>
<meta property='og:title' content='Ver Garfield (2004) Online HD'>
</head><body>
<button class='player-tab' data-type='server' data-domain='voe' data-lang='Español Latino'
  data-url='//api.cinehdplus.org/ir/player.php?h=" + TokenVoe + @"'>VOE</button>
<button class='player-tab' data-type='server' data-domain='streamtape' data-lang='Español Latino'
  data-url='//api.cinehdplus.org/ir/player.php?h=" + TokenLatino + @"'>LAT</button>
</body></html>";

        private class RoutingWebClient : TestWebClient
        {
            private readonly Func<WebRequest, WebResult> _router;

            public List<WebRequest> Requests { get; } = new List<WebRequest>();

            public RoutingWebClient(Func<WebRequest, WebResult> router) => _router = router;

            public override Task<WebResult> GetResultAsync(WebRequest request)
            {
                Requests.Add(request);
                var result = _router(request);
                if (result == null)
                    throw new InvalidOperationException("Unexpected request " + request.Url);
                result.Request = request;
                return Task.FromResult(result);
            }
        }

        private static WebResult Html(string body) => new WebResult
        {
            Status = HttpStatusCode.OK,
            ContentString = body
        };

        private static WebResult Redirect(string location) => new WebResult
        {
            Status = HttpStatusCode.Redirect,
            RedirectingTo = location
        };

        private static string B64(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));

        private static string LinkPage(string base64) =>
            $"<html><body><script>let hash='x', link = '{base64}';</script></body></html>";

        private static string Form(string action, params (string Name, string Value)[] inputs)
        {
            var fields = string.Concat(inputs.Select(i => $"<input name='{i.Name}' value='{i.Value}'>"));
            return $"<html><body><form method='post' action='{action}'>{fields}</form></body></html>";
        }

        private static bool HasField(WebRequest request, string name) =>
            request.Type == RequestType.POST &&
            (request.PostData?.Any(kv => kv.Key == name) ?? false);

        /// <summary>Replays the verified goto.php -> rd.php -> go_ddh.php -> redir_ddh.php -> fotise.com chain.</summary>
        private static string PostedToken(WebRequest request) =>
            request.PostData?.FirstOrDefault(kv => kv.Key == "url").Value is string u &&
            u.Contains("h=") ? u.Split("h=").Last().Split('&').First() : null;

        private static WebResult ChainOr(WebRequest request, string token, string fotiseResponse)
        {
            var url = request.Url;
            if (url == $"https://api.cinehdplus.org/ir/goto.php?h={token}")
                return Html(Form("rd.php", ("url", $"goto.php?h={token}")));
            if (url == "https://api.cinehdplus.org/ir/rd.php" && PostedToken(request) == token)
                return Redirect($"go_ddh.php?h={token}&dl=0");
            if (url == $"https://api.cinehdplus.org/ir/go_ddh.php?h={token}&dl=0")
                return Html(Form("redir_ddh.php", ("url", $"go_ddh.php?h={token}&dl=0"), ("dl", "0")));
            if (url == "https://api.cinehdplus.org/ir/redir_ddh.php" && PostedToken(request) == token)
                return Html(Form("https://fotise.com", ("vid", "abc"), ("hash", token)));
            if (url == "https://fotise.com/" && HasField(request, "vid") &&
                request.PostData.Any(kv => kv.Key == "hash" && kv.Value == token))
                return Html(fotiseResponse);
            return null;
        }

        private static WebResult DefaultRouter(WebRequest request)
        {
            var url = request.Url;
            if (url.StartsWith("https://cinehdplus.org/search/"))
                return Html(SearchHtml);
            if (url == "https://cinehdplus.org/series-tv-284368/garfield/")
                return Html(SeriesHtml);
            if (url == "https://cinehdplus.org/episodio-284370/garfield-1x1/")
                return Html(EpisodeHtml);
            if (url == "https://cinehdplus.org/episodio-284371/garfield-1x10/")
                return Html(Episode10Html);
            if (url == "https://cinehdplus.org/pelicula-156370/garfield/")
                return Html(MovieHtml);
            return ChainOr(request, TokenLatino, LinkPage(StreamtapeB64Latino))
                   ?? ChainOr(request, TokenCastellano, LinkPage(StreamtapeB64Castellano));
        }

        private static Func<WebRequest, WebResult> MirrorRouter(
            string episodeHtml, string movieHtml, params (string Token, string Response)[] chains)
        {
            return request =>
            {
                var url = request.Url;
                if (url.StartsWith("https://cinehdplus.org/search/"))
                    return Html(SearchHtml);
                if (url == "https://cinehdplus.org/series-tv-284368/garfield/")
                    return Html(SeriesHtml);
                if (url == "https://cinehdplus.org/episodio-284370/garfield-1x1/")
                    return Html(episodeHtml);
                if (url == "https://cinehdplus.org/episodio-284371/garfield-1x10/")
                    return Html(Episode10Html);
                if (url == "https://cinehdplus.org/pelicula-156370/garfield/")
                    return Html(movieHtml);
                var result = chains.Select(c => ChainOr(request, c.Token, c.Response))
                                   .FirstOrDefault(r => r != null);
                return result ?? ChainOr(request, TokenLatino, LinkPage(StreamtapeB64Latino))
                              ?? ChainOr(request, TokenCastellano, LinkPage(StreamtapeB64Castellano));
            };
        }

        private static (CineHDPlus Indexer, RoutingWebClient Client) CreateIndexer(
            Func<WebRequest, WebResult> router = null)
        {
            var client = new RoutingWebClient(router ?? DefaultRouter);
            var indexer = new CineHDPlus(configService: null, wc: client,
                                         l: LogManager.GetCurrentClassLogger(), ps: null,
                                         cs: new TestCacheService());
            return (indexer, client);
        }

        private static List<ReleaseInfo> ReleasesFor(CineHDPlus indexer, TorznabQuery query) =>
            indexer.ResultsForQuery(query, isMetaIndexer: false).Result.Releases.ToList();

        [Test]
        public void TvSearch_ResolvesStreamtapeMirrors_ForRequestedEpisode()
        {
            var (indexer, client) = CreateIndexer();
            var releases = ReleasesFor(indexer, new TorznabQuery
            {
                QueryType = "tvsearch",
                SearchTerm = "Garfield",
                Season = 1,
                Episode = "1"
            });

            Assert.That(releases, Has.Count.EqualTo(2),
                string.Join(" | ", releases.Select(r => r.Title + " => " + r.MagnetUri))
                + " ;; reqs: " + string.Join(" | ", client.Requests.Select(r => r.Type + " " + r.Url)));
            Assert.That(releases.All(r => r.Title.Contains("S01E01")), Is.True);
            Assert.That(releases.All(r => r.Title.Contains("2026")), Is.True);
            Assert.That(releases.All(r => r.MagnetUri.Host == "streamtape.com"), Is.True);
            Assert.That(releases.All(r => r.Title.EndsWith("STREAMTAPE-CineHDPlus")), Is.True);
            Assert.That(releases.Any(r => r.Title.Contains("Latino")), Is.True);
            Assert.That(releases.Any(r => r.Title.Contains("Castellano")), Is.True);
            Assert.That(releases.All(r => !r.Title.Contains("S01E10")), Is.True);

            // No distractor nor recommendation cards were fetched.
            Assert.That(client.Requests.Any(r => r.Url.Contains("totoro") || r.Url.Contains("pelicula-777777")), Is.False);
            // The anonymizer chain was followed with the expected POST fields.
            Assert.That(client.Requests.Any(r => r.Url == "https://api.cinehdplus.org/ir/rd.php" && HasField(r, "url")), Is.True);
            Assert.That(client.Requests.Any(r => r.Url == "https://fotise.com/" && HasField(r, "vid") && HasField(r, "hash")), Is.True);
        }

        [Test]
        public void TvSearch_Episode10_MatchesExactSlug()
        {
            var (indexer, client) = CreateIndexer();
            var releases = ReleasesFor(indexer, new TorznabQuery
            {
                QueryType = "tvsearch",
                SearchTerm = "Garfield",
                Season = 1,
                Episode = "10"
            });

            Assert.That(releases, Has.Count.EqualTo(1));
            Assert.That(releases[0].Title, Does.Contain("S01E10"));
            Assert.That(client.Requests.Any(r => r.Url.Contains("garfield-1x1/")), Is.False);
        }

        [Test]
        public void TvSearch_MissingEpisode_ReturnsZero()
        {
            var (indexer, _) = CreateIndexer();
            var releases = ReleasesFor(indexer, new TorznabQuery
            {
                QueryType = "tvsearch",
                SearchTerm = "Garfield",
                Season = 1,
                Episode = "999"
            });

            Assert.That(releases, Is.Empty);
        }

        [Test]
        public void TvSearch_WithoutEpisode_ReturnsZero()
        {
            var (indexer, _) = CreateIndexer();
            var releases = ReleasesFor(indexer, new TorznabQuery
            {
                QueryType = "tvsearch",
                SearchTerm = "Garfield",
                Season = 1
            });

            Assert.That(releases, Is.Empty);
        }

        [Test]
        public void MovieSearch_ReturnsMovieOnly_NotSeries()
        {
            var (indexer, client) = CreateIndexer();
            var releases = ReleasesFor(indexer, new TorznabQuery
            {
                QueryType = "search",
                SearchTerm = "Garfield 2004"
            });

            Assert.That(releases, Has.Count.EqualTo(2));
            Assert.That(releases.All(r => r.Title.StartsWith("Garfield (2004)")), Is.True);
            Assert.That(releases.All(r => !r.Title.Contains("S01")), Is.True);
            Assert.That(releases.Any(r => r.Title.Contains("2026")), Is.False);
            Assert.That(client.Requests.Any(r => r.Url.Contains("series-tv-") || r.Url.Contains("episodio-")), Is.False);
        }

        [Test]
        public void InvalidBase64Link_IsSkipped()
        {
            var (indexer, _) = CreateIndexer(request =>
            {
                var url = request.Url;
                if (url.StartsWith("https://cinehdplus.org/search/"))
                    return Html(SearchHtml);
                if (url == "https://cinehdplus.org/pelicula-156370/garfield/")
                    return Html(MovieHtml);
                return ChainOr(request, TokenLatino, LinkPage("%%%notbase64%%%"))
                       ?? ChainOr(request, TokenCastellano, LinkPage("%%%notbase64%%%"));
            });

            var releases = ReleasesFor(indexer, new TorznabQuery
            {
                QueryType = "search",
                SearchTerm = "Garfield"
            });

            Assert.That(releases, Is.Empty);
        }

        [Test]
        public void RedirectToExternalHost_IsRejected()
        {
            var (indexer, client) = CreateIndexer(request =>
            {
                var url = request.Url;
                if (url.StartsWith("https://cinehdplus.org/search/"))
                    return Html(SearchHtml);
                if (url == "https://cinehdplus.org/pelicula-156370/garfield/")
                    return Html(MovieHtml);
                if (url == $"https://api.cinehdplus.org/ir/goto.php?h={TokenLatino}" ||
                    url == $"https://api.cinehdplus.org/ir/goto.php?h={TokenCastellano}")
                    return Html(Form("rd.php", ("url", "x")));
                if (url == "https://api.cinehdplus.org/ir/rd.php")
                    return Redirect("https://www.google.com/search?q=x");
                return null;
            });

            var releases = ReleasesFor(indexer, new TorznabQuery
            {
                QueryType = "search",
                SearchTerm = "Garfield"
            });

            Assert.That(releases, Is.Empty);
            Assert.That(client.Requests.Any(r => r.Url.Contains("google.com")), Is.False);
        }

        [Test]
        public void FormWithExternalAction_IsRejected()
        {
            var (indexer, client) = CreateIndexer(request =>
            {
                var url = request.Url;
                if (url.StartsWith("https://cinehdplus.org/search/"))
                    return Html(SearchHtml);
                if (url == "https://cinehdplus.org/pelicula-156370/garfield/")
                    return Html(MovieHtml);
                // Intercept redir_ddh BEFORE ChainOr to return a form pointing at an external host.
                if (url == "https://api.cinehdplus.org/ir/redir_ddh.php")
                    return Html(Form("https://evil.example/post", ("vid", "x")));
                return ChainOr(request, TokenLatino, "<html></html>")
                       ?? ChainOr(request, TokenCastellano, "<html></html>");
            });

            var releases = ReleasesFor(indexer, new TorznabQuery
            {
                QueryType = "search",
                SearchTerm = "Garfield"
            });

            Assert.That(releases, Is.Empty);
            Assert.That(client.Requests.Any(r => r.Url.Contains("evil.example")), Is.False);
        }

        [Test]
        public void RedirectLoop_IsBounded()
        {
            var (indexer, client) = CreateIndexer(request =>
            {
                var url = request.Url;
                if (url.StartsWith("https://cinehdplus.org/search/"))
                    return Html(SearchHtml);
                if (url == "https://cinehdplus.org/pelicula-156370/garfield/")
                    return Html(MovieHtml);
                if (url.StartsWith("https://api.cinehdplus.org/ir/goto.php"))
                    return Redirect(url + "&again=1");
                return null;
            });

            var releases = ReleasesFor(indexer, new TorznabQuery
            {
                QueryType = "search",
                SearchTerm = "Garfield"
            });

            Assert.That(releases, Is.Empty);
            Assert.That(client.Requests.Count, Is.LessThanOrEqualTo(30)); // bounded by MaxResolveRequests
        }

        private static List<ReleaseInfo> TvReleases(CineHDPlus indexer) =>
            ReleasesFor(indexer, new TorznabQuery
            {
                QueryType = "tvsearch",
                SearchTerm = "Garfield",
                Season = 1,
                Episode = "1"
            });

        [Test]
        public void TvSearch_VoeMirror_EmitsVoeFirstWithTag()
        {
            var (indexer, _) = CreateIndexer(MirrorRouter(
                EpisodeVoeHtml, MovieHtml, (TokenVoe, LinkPage(B64(VoeUrlOk)))));

            var releases = TvReleases(indexer);

            Assert.That(releases, Has.Count.EqualTo(2),
                string.Join(" | ", releases.Select(r => r.Title + " => " + r.MagnetUri)));
            Assert.That(releases[0].MagnetUri.Host, Is.EqualTo("voe.sx"));
            Assert.That(releases[0].Title, Does.EndWith("VOE-CineHDPlus"));
            Assert.That(releases[0].Title, Does.Contain("Latino"));
            Assert.That(releases[1].MagnetUri.Host, Is.EqualTo("streamtape.com"));
            Assert.That(releases[1].Title, Does.EndWith("STREAMTAPE-CineHDPlus"));
        }

        [Test]
        public void TvSearch_VoeAfterTwoStreamtapes_IsNotExcluded()
        {
            var (indexer, _) = CreateIndexer(MirrorRouter(
                EpisodeVoeAfterStreamtapesHtml, MovieHtml, (TokenVoe, LinkPage(B64(VoeUrlOk)))));

            var releases = TvReleases(indexer);

            Assert.That(releases, Has.Count.EqualTo(2));
            Assert.That(releases[0].MagnetUri.Host, Is.EqualTo("voe.sx"));
            Assert.That(releases[1].MagnetUri.Host, Is.EqualTo("streamtape.com"));
            Assert.That(releases.Any(r => r.Title.EndsWith("VOE-CineHDPlus")), Is.True);
        }

        [Test]
        public void TvSearch_TwoVoeMirrors_RespectsTotalMirrorLimit()
        {
            var (indexer, _) = CreateIndexer(MirrorRouter(
                EpisodeTwoVoeHtml, MovieHtml,
                (TokenVoe, LinkPage(B64(VoeUrlOk))),
                (TokenVoe2, LinkPage(B64(VoeUrlOk2)))));

            var releases = TvReleases(indexer);

            Assert.That(releases, Has.Count.EqualTo(2));
            Assert.That(releases.All(r => r.MagnetUri.Host == "voe.sx"), Is.True);
            Assert.That(releases.All(r => r.Title.EndsWith("VOE-CineHDPlus")), Is.True);
        }

        [Test]
        public void TvSearch_VoeResolutionFailure_KeepsStreamtape()
        {
            var (indexer, _) = CreateIndexer(MirrorRouter(
                EpisodeVoeFailsHtml, MovieHtml, (TokenVoeFail, "<html></html>")));

            var releases = TvReleases(indexer);

            Assert.That(releases, Has.Count.EqualTo(1));
            Assert.That(releases[0].MagnetUri.Host, Is.EqualTo("streamtape.com"));
        }

        [Test]
        public void MovieSearch_VoeMirror_EmitsVoeFirst()
        {
            var (indexer, _) = CreateIndexer(MirrorRouter(
                EpisodeHtml, MovieVoeHtml, (TokenVoe, LinkPage(B64(VoeUrlOk)))));

            var releases = ReleasesFor(indexer, new TorznabQuery
            {
                QueryType = "search",
                SearchTerm = "Garfield 2004"
            });

            Assert.That(releases, Has.Count.EqualTo(2));
            Assert.That(releases[0].MagnetUri.Host, Is.EqualTo("voe.sx"));
            Assert.That(releases[0].Title, Does.EndWith("VOE-CineHDPlus"));
            Assert.That(releases[1].Title, Does.EndWith("STREAMTAPE-CineHDPlus"));
        }

        [TestCase("https://voe.sx/e/abc123def456")]
        [TestCase("https://voe.sx:443/e/abc123def456/")]
        public void TvSearch_VoeFinalValid_IsEmitted(string final)
        {
            var (indexer, _) = CreateIndexer(MirrorRouter(
                EpisodeVoeOnlyHtml, MovieHtml, (TokenVoe, LinkPage(B64(final)))));

            var releases = TvReleases(indexer);

            Assert.That(releases, Has.Count.EqualTo(1));
            Assert.That(releases[0].MagnetUri.Host, Is.EqualTo("voe.sx"));
            Assert.That(releases[0].Title, Does.EndWith("VOE-CineHDPlus"));
        }

        [TestCase("http://voe.sx/e/abc123def456")]
        [TestCase("https://user:pw@voe.sx/e/abc123def456")]
        [TestCase("https://voe.sx:8443/e/abc123def456")]
        [TestCase("https://voe.sx/e/abc123def456?x=1")]
        [TestCase("https://voe.sx/e/abc123def456#frag")]
        [TestCase("https://voe.sx.evil/e/abc123def456")]
        [TestCase("https://juliaeachsomeone.com/e/abc123def456")]
        [TestCase("https://voe.sx/e/abc123def45")]
        [TestCase("https://voe.sx/e/ABC123DEF456")]
        [TestCase("https://voe.sx/v/abc123def456")]
        [TestCase("https://127.0.0.1/e/abc123def456")]
        public void TvSearch_VoeFinalInvalid_IsSkipped(string final)
        {
            var (indexer, client) = CreateIndexer(MirrorRouter(
                EpisodeVoeOnlyHtml, MovieHtml, (TokenVoe, LinkPage(B64(final)))));

            var releases = TvReleases(indexer);

            Assert.That(releases, Is.Empty,
                string.Join(" | ", releases.Select(r => r.MagnetUri.AbsoluteUri)));
            // The decoded host is rejected locally; it must never be fetched.
            Assert.That(client.Requests.All(r =>
                r.Url.StartsWith("https://api.cinehdplus.org/") ||
                r.Url.StartsWith("https://fotise.com/") ||
                r.Url.StartsWith("https://cinehdplus.org/")), Is.True);
        }
    }
}
