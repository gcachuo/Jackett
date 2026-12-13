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
    public class ClasicosAnimadosTests
    {
        private const string PostUrl = "https://clasicosanimados.net/garfield-y-sus-amigos/";
        private const string UnrelatedUrl = "https://clasicosanimados.net/otro-show/";
        private const string PasteUrl = "https://classicpaste.org/p/abc";

        private class RoutingWebClient : TestWebClient
        {
            private readonly Func<WebRequest, WebResult> _router;
            public ConcurrentBag<WebRequest> Requests { get; } = new ConcurrentBag<WebRequest>();

            public RoutingWebClient(Func<WebRequest, WebResult> router) => _router = router;

            public override Task<WebResult> GetResultAsync(WebRequest request)
            {
                Requests.Add(request);
                var result = _router(request) ?? Html("");
                result.Request = request;
                return Task.FromResult(result);
            }
        }

        private static WebResult Html(string body) => new WebResult
        {
            Status = HttpStatusCode.OK,
            ContentString = body
        };

        private static string Listing(params (string Link, string Title)[] posts) =>
            "<html><body><main>" + string.Concat(posts.Select(p =>
                "<div class='PdP_card'><a href='" + p.Link + "'>x</a>" +
                "<div class='card_titulo'>" + p.Title + "</div><img src='https://clasicosanimados.net/p.jpg'/></div>")) +
            "</main></body></html>";

        private static string Detail(string pasteUrl = PasteUrl) =>
            "<html><body><meta property='article:section' content='Series'/>" +
            "<a href='" + pasteUrl + "'>ver</a></body></html>";

        private static string Paste(params string[] targetUrls) =>
            "<html><body>" + string.Concat(targetUrls.Select(u =>
            {
                var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(u));
                return "<a href='https://gourlpaste.com/o.php?l=" + Uri.EscapeDataString(b64) + "'>link</a>";
            })) + "</body></html>";

        private static ClasicosAnimados CreateIndexer(Func<WebRequest, WebResult> router, out RoutingWebClient client)
        {
            client = new RoutingWebClient(router);
            return new ClasicosAnimados(null, client, LogManager.GetCurrentClassLogger(), null, new TestCacheService());
        }

        [Test]
        public void PreFiltersNonMatchingCardsAndStopsOnFirstPageWithReleases()
        {
            var indexer = CreateIndexer(req =>
            {
                if (req.Url == PostUrl)
                    return Html(Detail());
                if (req.Url == PasteUrl)
                    return Html(Paste("https://mega.nz/file/garfield1"));
                if (req.Url.Contains("/page/"))
                    return Html("");
                return Html(Listing((UnrelatedUrl, "Otra Serie"), (PostUrl, "Garfield y sus amigos")));
            }, out var client);

            var q = new TorznabQuery { QueryType = "tvsearch", SearchTerm = "Garfield" };
            var releases = indexer.ResultsForQuery(q, isMetaIndexer: false).Result.Releases.ToList();

            Assert.That(releases, Has.Count.EqualTo(1));
            Assert.That(releases[0].MagnetUri.ToString(), Is.EqualTo("https://mega.nz/file/garfield1"));
            Assert.That(releases[0].Title, Does.Contain("MEGA-ClasicosAnimados"));
            Assert.That(client.Requests.Any(r => r.Url == UnrelatedUrl), Is.False);
            Assert.That(client.Requests.Any(r => r.Url.Contains("/page/")), Is.False);
        }

        [Test]
        public void StopsOnNon200ListingPage()
        {
            var indexer = CreateIndexer(req =>
            {
                if (req.Url.Contains("/page/2/"))
                    return new WebResult { Status = HttpStatusCode.NotFound, ContentString = Listing((PostUrl, "Garfield y sus amigos")) };
                if (req.Url.Contains("/page/3/"))
                    throw new InvalidOperationException("Should not request page 3 after 404");
                return Html(Listing());
            }, out var client);

            var q = new TorznabQuery { QueryType = "tvsearch", SearchTerm = "Garfield" };
            var releases = indexer.ResultsForQuery(q, isMetaIndexer: false).Result.Releases.ToList();

            Assert.That(releases, Is.Empty);
            Assert.That(client.Requests.Any(r => r.Url.Contains("/page/3/")), Is.False);
        }
    }
}
