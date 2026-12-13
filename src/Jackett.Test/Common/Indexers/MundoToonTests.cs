using System;
using System.Collections.Concurrent;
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
    public class MundoToonTests
    {
        private const string PostUrl = "https://mundotoon.com/the-new-adventures-of-winnie-the-pooh/";
        private const string PostUrl2 = "https://mundotoon.com/winnie-the-pooh-otro/";
        private const string MovieUrl = "https://mundotoon.com/winnie-the-pooh-pelicula/";
        private const string PasteUrl = "https://todopaste.com/p/xyz";
        private const string PasteUrl2 = "https://todopaste.com/p/abc";

        private const string CardTitle =
            "Winnie the Pooh: Las nuevas aventuras: Temp (1-4) [1080p] [2026]";

        private const string FullHeading =
            " Winnie the Pooh: Las nuevas aventuras: Temp (1-4) [1080p] &ndash; " +
            "Espa&ntilde;ol Latino [2026] (1988) Temporadas: 4 WEB-DL 720p Espa&ntilde;ol Latino [Mega] ";

        private static readonly (string Token, string Icon)[] AllGates =
        {
            ("MEGA1", "Mega"), ("MEDIAFIRE1", "Mediafire"), ("GDRIVE1", "Gdrive")
        };

        private class RoutingWebClient : TestWebClient
        {
            private readonly Func<WebRequest, WebResult> _router;

            public ConcurrentBag<WebRequest> Requests { get; } = new ConcurrentBag<WebRequest>();
            public ConcurrentBag<WebRequest> UnexpectedRequests { get; } = new ConcurrentBag<WebRequest>();

            public RoutingWebClient(Func<WebRequest, WebResult> router) => _router = router;

            public override Task<WebResult> GetResultAsync(WebRequest request)
            {
                Requests.Add(request);
                var result = _router(request);
                if (result == null && request.Url.StartsWith("https://mundotoon.com/"))
                    result = Html("");
                if (result == null)
                {
                    UnexpectedRequests.Add(request);
                    throw new InvalidOperationException("Unexpected request " + request.Url);
                }
                result.Request = request;
                return Task.FromResult(result);
            }
        }

        private static WebResult Html(string body) => new WebResult
        {
            Status = HttpStatusCode.OK,
            ContentString = body
        };

        private static string Listing(params (string Link, string Title, string Type)[] posts) =>
            "<html><body>" + string.Concat(posts.Select(p =>
                "<article class='article-loop'><a href='" + p.Link + "'>x</a>" +
                "<div class='card_titulo'>" + p.Title + "</div>" +
                "<div class='card_tipo'>" + p.Type + "</div><img src='https://mundotoon.com/poster.jpg'/></article>")) +
            "</body></html>";

        private static string Detail(string heading, string pasteUrl = PasteUrl) =>
            "<html><body><h1 class='koyomi-hero-title'>" + heading + "</h1>" +
            (pasteUrl == null ? "" : "<a class='imgb_pub' href='" + pasteUrl + "'>ver</a>") +
            "</body></html>";

        private static string DetailNoHero(string extra, string pasteUrl = PasteUrl) =>
            "<html><body>" + extra +
            (pasteUrl == null ? "" : "<a class='imgb_pub' href='" + pasteUrl + "'>ver</a>") +
            "</body></html>";

        private static string Paste(params (string Token, string Icon)[] gates) =>
            "<html><body>" + string.Concat(gates.Select(g =>
                "<a href='https://todopaste.com/go/" + g.Token + "'><img src='/icons/" + g.Icon + ".webp'/></a>")) +
            "</body></html>";

        private static Func<WebRequest, WebResult> Router(
            string listing, Dictionary<string, string> pages = null, HashSet<string> failing = null) =>
            request =>
            {
                var url = request.Url;
                if (failing != null && failing.Contains(url))
                    throw new Exception("network error");
                if (url.Contains("/page/"))
                    return Html("");
                if (url.Contains("?s=") || url == "https://mundotoon.com/")
                    return Html(listing);
                return pages != null && pages.TryGetValue(url, out var body) ? Html(body) : null;
            };

        private static (MundoToon Indexer, RoutingWebClient Client) CreateIndexer(
            Func<WebRequest, WebResult> router)
        {
            var client = new RoutingWebClient(router);
            var indexer = new MundoToon(configService: null, wc: client,
                                        l: LogManager.GetCurrentClassLogger(), ps: null,
                                        cs: new TestCacheService());
            return (indexer, client);
        }

        private static List<ReleaseInfo> ReleasesFor(MundoToon indexer, TorznabQuery query) =>
            indexer.ResultsForQuery(query, isMetaIndexer: false).Result.Releases.ToList();

        private static TorznabQuery TvQuery(string term) => new TorznabQuery
        {
            QueryType = "tvsearch",
            SearchTerm = term,
            Season = 1,
            Episode = "1"
        };

        [Test]
        public void TvSearch_UsesDetailHeading_PreservingPublishedYear()
        {
            var (indexer, client) = CreateIndexer(Router(
                Listing((PostUrl, CardTitle, "Serie")),
                new Dictionary<string, string>
                {
                    [PostUrl] = Detail(FullHeading),
                    [PasteUrl] = Paste(AllGates)
                }));

            var releases = ReleasesFor(indexer, TvQuery("Las nuevas aventuras de Winnie the Pooh"));

            Assert.That(releases, Has.Count.EqualTo(3),
                "reqs: " + string.Join(" | ", client.Requests.Select(r => r.Url)));
            Assert.That(releases.All(r => r.Title.Contains("(1988)")), Is.True);
            Assert.That(releases.All(r => r.Title.Contains("WEB-DL")), Is.True);
            Assert.That(releases.Any(r => r.Title.EndsWith("MEGA-MundoToon")), Is.True);
            Assert.That(releases.Any(r => r.Title.EndsWith("MEDIAFIRE-MundoToon")), Is.True);
            Assert.That(releases.Any(r => r.Title.EndsWith("GDRIVE-MundoToon")), Is.True);
            Assert.That(releases.All(r => r.Details.ToString() == PostUrl), Is.True);
            Assert.That(releases.All(r => r.MagnetUri.Host == "todopaste.com" && r.Guid.Host == "todopaste.com"), Is.True);
            Assert.That(releases.All(r => r.Seeders == 1 && r.Size == 1073741824), Is.True);
            Assert.That(releases.All(r => r.Category.Contains(TorznabCatType.TVAnime.ID)), Is.True);
            Assert.That(client.Requests.Count(r => r.Url == PostUrl), Is.EqualTo(1));
            Assert.That(client.Requests.Count(r => r.Url == PasteUrl), Is.EqualTo(1));
            Assert.That(client.Requests.All(r => !r.Url.Contains("/go/")), Is.True);
            Assert.That(client.UnexpectedRequests, Is.Empty);
        }

        [Test]
        public void TvSearch_DetailHeading_NestedElementsAndEntities_AreDecodedOnce()
        {
            var heading = "  Winnie <b>the</b> Pooh   Las <i>nuevas</i> Aventuras &amp;amp;   (1988)   ";
            var (indexer, client) = CreateIndexer(Router(
                Listing((PostUrl, CardTitle, "Serie")),
                new Dictionary<string, string>
                {
                    [PostUrl] = Detail(heading),
                    [PasteUrl] = Paste(("MEGA1", "Mega"))
                }));

            var releases = ReleasesFor(indexer, TvQuery("Las nuevas aventuras de Winnie the Pooh"));

            Assert.That(releases, Has.Count.EqualTo(1));
            var title = releases[0].Title;
            Assert.That(title.Contains("Winnie.the.Pooh.Las.nuevas.Aventuras"), Is.True);
            Assert.That(title.Contains("&amp;"), Is.True);
            Assert.That(title.Contains("  "), Is.False);
            Assert.That(title.Contains("(1988)"), Is.True);
            Assert.That(client.UnexpectedRequests, Is.Empty);
        }

        [Test]
        public void TvSearch_MissingHeroHeading_FallsBackToCardTitle()
        {
            var (indexer, client) = CreateIndexer(Router(
                Listing((PostUrl, "Winnie the Pooh Las nuevas aventuras Clasico", "Serie")),
                new Dictionary<string, string>
                {
                    [PostUrl] = DetailNoHero("<h2>Sub</h2>"),
                    [PasteUrl] = Paste(("MEGA1", "Mega"))
                }));

            var releases = ReleasesFor(indexer, TvQuery("Las nuevas aventuras de Winnie the Pooh"));

            Assert.That(releases, Has.Count.EqualTo(1));
            Assert.That(releases[0].Title.StartsWith("Winnie.the.Pooh.Las.nuevas.aventuras.Clasico."), Is.True);
            Assert.That(releases[0].Title.Contains("(1988)"), Is.False);
            Assert.That(client.UnexpectedRequests, Is.Empty);
        }

        [Test]
        public void TvSearch_BlankHeroHeading_FallsBackToCardTitle()
        {
            var (indexer, client) = CreateIndexer(Router(
                Listing((PostUrl, "Winnie the Pooh Las nuevas aventuras Clasico", "Serie")),
                new Dictionary<string, string>
                {
                    [PostUrl] = Detail("   \n\t  "),
                    [PasteUrl] = Paste(("MEGA1", "Mega"))
                }));

            var releases = ReleasesFor(indexer, TvQuery("Las nuevas aventuras de Winnie the Pooh"));

            Assert.That(releases, Has.Count.EqualTo(1));
            Assert.That(releases[0].Title.StartsWith("Winnie.the.Pooh.Las.nuevas.aventuras.Clasico."), Is.True);
            Assert.That(client.UnexpectedRequests, Is.Empty);
        }

        [Test]
        public void TvSearch_UnrelatedGenericHeadings_AreIgnored()
        {
            var extra = "<h1>Otra Obra (2000)</h1>" +
                        "<div class='relacionados'><h1 class='card_titulo'>Relacionado (1999)</h1></div>";
            var (indexer, client) = CreateIndexer(Router(
                Listing((PostUrl, "Winnie the Pooh Las nuevas aventuras Clasico", "Serie")),
                new Dictionary<string, string>
                {
                    [PostUrl] = DetailNoHero(extra),
                    [PasteUrl] = Paste(("MEGA1", "Mega"))
                }));

            var releases = ReleasesFor(indexer, TvQuery("Las nuevas aventuras de Winnie the Pooh"));

            Assert.That(releases, Has.Count.EqualTo(1));
            Assert.That(releases[0].Title.StartsWith("Winnie.the.Pooh.Las.nuevas.aventuras.Clasico."), Is.True);
            Assert.That(releases[0].Title.Contains("(2000)"), Is.False);
            Assert.That(releases[0].Title.Contains("(1999)"), Is.False);
            Assert.That(client.UnexpectedRequests, Is.Empty);
        }

        [Test]
        public void TvSearch_MismatchedDetailHeading_DropsPost()
        {
            var (indexer, client) = CreateIndexer(Router(
                Listing((PostUrl, CardTitle, "Serie")),
                new Dictionary<string, string>
                {
                    [PostUrl] = Detail(" Mi Villano Favorito (2010) WEB-DL "),
                    [PasteUrl] = Paste(("MEGA1", "Mega"))
                }));

            var releases = ReleasesFor(indexer, TvQuery("Las nuevas aventuras de Winnie the Pooh"));

            Assert.That(releases, Is.Empty);
            Assert.That(client.UnexpectedRequests, Is.Empty);
        }

        [Test]
        public void TvSearch_MismatchedCardTitle_StaysDropped_EvenWhenHeadingMatches()
        {
            var (indexer, client) = CreateIndexer(Router(
                Listing((PostUrl, "Mi Villano Favorito", "Serie")),
                new Dictionary<string, string>
                {
                    [PostUrl] = Detail(FullHeading),
                    [PasteUrl] = Paste(("MEGA1", "Mega"))
                }));

            var releases = ReleasesFor(indexer, TvQuery("Las nuevas aventuras de Winnie the Pooh"));

            Assert.That(releases, Is.Empty);
            Assert.That(client.UnexpectedRequests, Is.Empty);
        }

        [Test]
        public void TvSearch_DetailWithoutPasteButton_EmitsNoReleases()
        {
            var (indexer, client) = CreateIndexer(Router(
                Listing((PostUrl, CardTitle, "Serie")),
                new Dictionary<string, string>
                {
                    [PostUrl] = Detail(FullHeading, pasteUrl: null)
                }));

            var releases = ReleasesFor(indexer, TvQuery("Las nuevas aventuras de Winnie the Pooh"));

            Assert.That(releases, Is.Empty);
            Assert.That(client.Requests.Any(r => r.Url == PostUrl), Is.True);
            Assert.That(client.UnexpectedRequests, Is.Empty);
        }

        [Test]
        public void TvSearch_OneFailingPost_KeepsOtherPostReleases()
        {
            var (indexer, client) = CreateIndexer(Router(
                Listing(
                    (PostUrl, CardTitle, "Serie"),
                    (PostUrl2, "Winnie the Pooh Las nuevas aventuras Otra", "Serie")),
                new Dictionary<string, string>
                {
                    [PostUrl] = Detail(FullHeading),
                    [PasteUrl] = Paste(AllGates)
                },
                failing: new HashSet<string> { PostUrl2 }));

            var releases = ReleasesFor(indexer, TvQuery("Las nuevas aventuras de Winnie the Pooh"));

            Assert.That(releases, Has.Count.EqualTo(3),
                "reqs: " + string.Join(" | ", client.Requests.Select(r => r.Url)));
            Assert.That(releases.All(r => r.Details.ToString() == PostUrl), Is.True);
            Assert.That(releases.All(r => r.Title.Contains("(1988)")), Is.True);
            Assert.That(client.Requests.Any(r => r.Url == PostUrl2), Is.True);
            Assert.That(client.UnexpectedRequests, Is.Empty);
        }

        [Test]
        public void MovieSearch_UsesDetailHeading_AndKeepsMovieCategory()
        {
            var (indexer, client) = CreateIndexer(Router(
                Listing((MovieUrl, "Winnie the Pooh Pelicula Completa", "Película")),
                new Dictionary<string, string>
                {
                    [MovieUrl] = Detail(" Winnie the Pooh Pelicula (2011) WEB-DL 1080p "),
                    [PasteUrl] = Paste(("MEGA1", "Mega"))
                }));

            var releases = ReleasesFor(indexer, new TorznabQuery { QueryType = "search", SearchTerm = "Winnie Pooh Pelicula" });

            Assert.That(releases, Has.Count.EqualTo(1));
            Assert.That(releases[0].Title.Contains("Pelicula.(2011).WEB-DL"), Is.True);
            Assert.That(releases[0].Category.Contains(TorznabCatType.MoviesHD.ID), Is.True);
            Assert.That(releases[0].Category.Contains(TorznabCatType.TVAnime.ID), Is.False);
            Assert.That(client.UnexpectedRequests, Is.Empty);
        }

        [Test]
        public void Rss_UsesDetailHeading_WithoutSearchGuard()
        {
            var (indexer, client) = CreateIndexer(Router(
                Listing((PostUrl, "Cualquier Titulo", "Serie")),
                new Dictionary<string, string>
                {
                    [PostUrl] = Detail(" Otra Cosa (1999) WEB-DL "),
                    [PasteUrl] = Paste(("MEGA1", "Mega"))
                }));

            var releases = ReleasesFor(indexer, new TorznabQuery { QueryType = "search" });

            Assert.That(releases, Has.Count.EqualTo(1),
                "reqs: " + string.Join(" | ", client.Requests.Select(r => r.Url)));
            Assert.That(releases[0].Title.Contains("Otra.Cosa.(1999)"), Is.True);
            Assert.That(client.UnexpectedRequests, Is.Empty);
        }

        [Test]
        public void TvSearch_ParallelPosts_DoNotMixTitleAndGates()
        {
            var (indexer, client) = CreateIndexer(Router(
                Listing(
                    (PostUrl, "Winnie the Pooh Pack A", "Serie"),
                    (PostUrl2, "Winnie the Pooh Pack B", "Serie")),
                new Dictionary<string, string>
                {
                    [PostUrl] = Detail(" Winnie the Pooh Aventuras (1988) WEB-DL "),
                    [PasteUrl] = Paste(("AAA", "Mega")),
                    [PostUrl2] = Detail(" Winnie the Pooh Reunion (1999) WEB-DL ", PasteUrl2),
                    [PasteUrl2] = Paste(("BBB", "Gdrive"))
                }));

            var releases = ReleasesFor(indexer, TvQuery("Winnie the Pooh"));

            Assert.That(releases, Has.Count.EqualTo(2));
            var a = releases.Single(r => r.Details.ToString() == PostUrl);
            var b = releases.Single(r => r.Details.ToString() == PostUrl2);
            Assert.That(a.Title.Contains("Aventuras.(1988)"), Is.True);
            Assert.That(a.MagnetUri.ToString(), Is.EqualTo("https://todopaste.com/go/AAA"));
            Assert.That(b.Title.Contains("Reunion.(1999)"), Is.True);
            Assert.That(b.MagnetUri.ToString(), Is.EqualTo("https://todopaste.com/go/BBB"));
            Assert.That(client.UnexpectedRequests, Is.Empty);
        }

        [Test]
        public void PreFiltersNonMatchingCardsBeforeFetchingDetailAndStopsPagination()
        {
            const string unrelatedUrl = "https://mundotoon.com/unrelated-show/";
            var (indexer, client) = CreateIndexer(Router(
                Listing(
                    (unrelatedUrl, "Totally Different Show", "Serie"),
                    (PostUrl, CardTitle, "Serie")),
                new Dictionary<string, string>
                {
                    [PostUrl] = Detail(FullHeading),
                    [PasteUrl] = Paste(("MEGA1", "Mega"))
                }));

            var releases = ReleasesFor(indexer, TvQuery("Winnie the Pooh"));

            Assert.That(releases, Has.Count.EqualTo(1));
            Assert.That(client.Requests.Any(r => r.Url == unrelatedUrl), Is.False);
            Assert.That(client.Requests.Any(r => r.Url.Contains("/page/")), Is.False);
        }

        [Test]
        public void StopsOnNon200ListingPage()
        {
            var (indexer, client) = CreateIndexer(req =>
            {
                if (req.Url.Contains("/page/2/"))
                    return new WebResult { Status = HttpStatusCode.NotFound, ContentString = Listing((PostUrl, CardTitle, "Serie")) };
                if (req.Url.Contains("/page/3/"))
                    throw new InvalidOperationException("Should not request page 3 after 404");
                return Html(Listing());
            });

            var releases = ReleasesFor(indexer, TvQuery("Winnie the Pooh"));

            Assert.That(releases, Is.Empty);
            Assert.That(client.Requests.Any(r => r.Url.Contains("/page/3/")), Is.False);
        }
    }
}
