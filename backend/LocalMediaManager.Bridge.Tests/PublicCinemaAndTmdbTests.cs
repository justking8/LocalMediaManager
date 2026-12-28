using System.Net;
using System.Text;
using LocalMediaManager.Bridge;
using LocalMediaManager.Migration;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LocalMediaManager.Bridge.Tests;

public sealed class PublicCinemaAndTmdbTests
{
    [Fact]
    public void CinemaMovieTitleParser_ExtractsBilingualTitleYearAndExplicitDoubanId()
    {
        CinemaTitleParseResult bilingual = CinemaMovieTitleParser.ParseFileName(
            "星际穿越.Interstellar.2014.2160p.UHD.BluRay.REMUX.HEVC.Atmos-WiKi.mkv");
        Assert.Equal("星际穿越", bilingual.QueryTitle);
        Assert.Equal("Interstellar", bilingual.AlternateEnglishTitle);
        Assert.Equal(2014, bilingual.Year);
        Assert.Null(bilingual.ExplicitDoubanId);

        CinemaTitleParseResult reverseBilingual = CinemaMovieTitleParser.ParseFileName(
            "Inception.盗梦空间.2010.1080p.BluRay.mkv");
        Assert.Equal("盗梦空间", reverseBilingual.QueryTitle);
        Assert.Equal("Inception", reverseBilingual.AlternateEnglishTitle);
        Assert.Equal(2010, reverseBilingual.Year);

        CinemaTitleParseResult english = CinemaMovieTitleParser.ParseFileName(
            "The.Matrix.1999.1080p.BluRay.x264-GROUP.mkv");
        Assert.Equal("The Matrix", english.QueryTitle);
        Assert.Equal("The Matrix", english.AlternateEnglishTitle);
        Assert.Equal(1999, english.Year);

        CinemaTitleParseResult explicitId = CinemaMovieTitleParser.ParseFileName(
            "Interstellar (2014) {douban-1889243}.mp4");
        Assert.Equal("Interstellar", explicitId.QueryTitle);
        Assert.Equal(2014, explicitId.Year);
        Assert.Equal("1889243", explicitId.ExplicitDoubanId);

        CinemaTitleParseResult parentFallback = CinemaMovieTitleParser.ParseFileName(
            "movie.mkv",
            "霸王别姬 (1993)");
        Assert.Equal("霸王别姬", parentFallback.QueryTitle);
        Assert.Null(parentFallback.AlternateEnglishTitle);
        Assert.Equal(1993, parentFallback.Year);
    }

    [Fact]
    public async Task DoubanMovieProvider_ParsesSuggestRexxarDetailCreditsAndPhotos_AndRefererHelperWorks()
    {
        var seenReferers = new List<string?>();
        using var handler = new StubHttpHandler(req => {
            seenReferers.Add(req.Headers.Referrer?.ToString());
            string uri = req.RequestUri!.ToString();
            if (uri.Contains("movie.douban.com/j/subject_suggest")) {
                return JsonResponse("""
                    [
                      {"id":"1889243","title":"星际穿越","sub_title":"Interstellar","year":"2014","type":"movie","img":"https://img3.doubanio.com/view/photo/s_ratio_poster/public/p2614988097.jpg"},
                      {"id":"1054524","title":"克里斯托弗·诺兰","type":"celebrity","img":"https://img1.doubanio.com/c.jpg"}
                    ]
                    """);
            }
            if (uri.EndsWith("/rexxar/api/v2/movie/1889243", StringComparison.Ordinal)) {
                return JsonResponse("""
                    {
                      "id": "1889243",
                      "title": "星际穿越",
                      "original_title": "Interstellar",
                      "year": "2014",
                      "pubdate": ["2014-11-12(中国大陆)", "2014-11-07(美国)"],
                      "durations": ["169分钟"],
                      "genres": ["剧情", "科幻", "冒险"],
                      "countries": ["美国", "英国"],
                      "rating": {"value": 9.4, "max": 10},
                      "intro": "近未来的地球黄沙遍野，小麦、秋葵等基础农作物相继因枯萎病灭绝。",
                      "pic": {"large": "https://img3.doubanio.com/view/photo/m_ratio_poster/public/p2614988097.jpg"},
                      "directors": [{"name": "克里斯托弗·诺兰"}],
                      "actors": [{"name": "马修·麦康纳"}]
                    }
                    """);
            }
            if (uri.EndsWith("/rexxar/api/v2/movie/1889243/credits", StringComparison.Ordinal)) {
                return JsonResponse("""
                    {
                      "items": [
                        {"category": "导演", "name": "克里斯托弗·诺兰"},
                        {"category": "演员", "name": "马修·麦康纳", "avatar": {"large": "https://img3.doubanio.com/view/celebrity/m/public/p673.jpg"}},
                        {"category": "演员", "name": "安妮·海瑟薇", "avatar": {"large": "https://img1.doubanio.com/view/celebrity/m/public/p10467.jpg"}}
                      ]
                    }
                    """);
            }
            if (uri.Contains("/rexxar/api/v2/movie/1889243/photos")) {
                return JsonResponse("""
                    {
                      "photos": [
                        {"image": {"large": {"url": "https://img2.doubanio.com/view/photo/l/public/p2208063011.jpg"}}},
                        {"image": {"large": {"url": "https://img2.doubanio.com/view/photo/l/public/p2208063012.jpg"}}}
                      ]
                    }
                    """);
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var douban = new DoubanMovieProvider(testHandler: handler);
        IReadOnlyList<MetadataSearchResult> matches = await douban.SearchMoviesAsync("星际穿越", "Interstellar", 2014, ProviderNetworkSettingsDto.Default, CancellationToken.None);
        Assert.Single(matches); // celebrity filtered out
        Assert.Equal("Douban", matches[0].Provider);
        Assert.Equal("1889243", matches[0].ExternalId);
        Assert.Equal("豆瓣 #1889243 · 2014", matches[0].Code);

        ProviderMetadata? detail = await douban.FetchMovieDetailAsync("1889243", ProviderNetworkSettingsDto.Default, CancellationToken.None);
        Assert.NotNull(detail);
        Assert.Equal("Douban", detail!.Provider);
        Assert.Equal(string.Empty, detail.Code);
        Assert.Equal("星际穿越", detail.Title);
        Assert.Equal("Interstellar", detail.OriginalTitle);
        Assert.Equal("2014-11-12", detail.ReleaseDate);
        Assert.Equal(169 * 60, detail.DurationSeconds);
        Assert.Equal(9.4m, detail.Rating);
        Assert.Equal("克里斯托弗·诺兰", detail.Director);
        Assert.Equal("美国", detail.Country);
        Assert.Equal(["剧情", "科幻", "冒险"], detail.Genres);
        Assert.Equal(["马修·麦康纳", "安妮·海瑟薇"], detail.Actors);
        Assert.Equal(2, detail.ActorImages!.Count);
        Assert.Contains(detail.Images, i => i.Type == "Poster" && i.Url.Contains("/l_ratio_poster/"));
        Assert.Contains(detail.FallbackImages!, i => i.Type == "Poster" && i.Url.Contains("/m_ratio_poster/"));
        Assert.Contains(detail.Images, i => i.Type == "Fanart" && i.Url.EndsWith("p2208063011.jpg"));
        Assert.Contains(detail.Images, i => i.Type == "Preview" && i.Url.EndsWith("p2208063012.jpg"));
        Assert.All(seenReferers, r => Assert.NotNull(r));

        // Verify ImageDownloadService.RefererFor supplies movie.douban.com for doubanio.com images
        Uri? doubanImgRef = ImageDownloadService.RefererFor(
            new Uri("https://img3.doubanio.com/view/photo/l_ratio_poster/public/p2614988097.jpg"),
            new ImageDownloadOptions(UseKnownSourceReferer: true));
        Assert.Equal("https://movie.douban.com/", doubanImgRef?.ToString());
    }

    [Fact]
    public async Task CinemaMetadataService_FallsBackToAppleItunesWhenDoubanRateLimited()
    {
        using var doubanHandler = new StubHttpHandler(_ => new HttpResponseMessage((HttpStatusCode)429));
        using var itunesHandler = new StubHttpHandler(req => {
            string uri = req.RequestUri!.ToString();
            if (uri.Contains("itunes.apple.com/search")) {
                return JsonResponse("""
                    {
                      "resultCount": 2,
                      "results": [
                        {"kind": "tv-episode", "trackId": 111, "trackName": "Ignored Episode"},
                        {"kind": "feature-movie", "trackId": 960891136, "trackName": "Interstellar", "artistName": "Christopher Nolan", "primaryGenreName": "Sci-Fi & Fantasy", "releaseDate": "2014-11-07T08:00:00Z", "trackTimeMillis": 10154613, "artworkUrl100": "https://is1-ssl.mzstatic.com/poster/100x100bb.jpg"}
                      ]
                    }
                    """);
            }
            if (uri.Contains("itunes.apple.com/lookup")) {
                return JsonResponse("""
                    {
                      "resultCount": 1,
                      "results": [
                        {"kind": "feature-movie", "trackId": 960891136, "trackName": "Interstellar", "artistName": "Christopher Nolan", "primaryGenreName": "Sci-Fi & Fantasy", "releaseDate": "2014-11-07T08:00:00Z", "trackTimeMillis": 10154613, "country": "USA", "trackViewUrl": "https://itunes.apple.com/us/movie/interstellar/id960891136", "artworkUrl100": "https://is1-ssl.mzstatic.com/poster/100x100bb.jpg", "longDescription": "A team of explorers travel through a wormhole in space."}
                      ]
                    }
                    """);
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var service = new CinemaMetadataService(
            new DoubanMovieProvider(testHandler: doubanHandler),
            new AppleItunesMovieProvider(testHandler: itunesHandler));

        var (candidates, warnings) = await service.SearchCandidatesAsync("星际穿越", "Interstellar", 2014, null, ProviderNetworkSettingsDto.Default, CancellationToken.None);
        Assert.Single(candidates);
        Assert.Equal("iTunes", candidates[0].Source);
        Assert.Equal("960891136", candidates[0].ExternalId);
        Assert.Contains(warnings, w => w.Contains("Apple iTunes"));

        var warnLogs = new List<string>();
        ProviderMetadata? detail = await service.AutoResolveAndFetchAsync(
            "星际穿越", "Interstellar", 2014, null, ProviderNetworkSettingsDto.Default,
            null, (msg, _) => { warnLogs.Add(msg); return Task.CompletedTask; }, CancellationToken.None);
        Assert.NotNull(detail);
        Assert.Equal("iTunes", detail!.Provider);
        Assert.Equal("Interstellar", detail.Title);
        Assert.Equal("Christopher Nolan", detail.Director);
        Assert.Equal("2014-11-07", detail.ReleaseDate);
        Assert.Equal(10154, detail.DurationSeconds);
        Assert.Contains(detail.Images, i => i.Type == "Poster" && i.Url.Contains("600x900bb"));
        Assert.NotEmpty(warnLogs);
    }

    [Fact]
    public async Task PublicCinemaService_StrictlyIsolatesPrivateLibrariesMoviesActorsAndImages()
    {
        string root = Path.Combine(Path.GetTempPath(), "lmm-public-cinema-iso", Guid.NewGuid().ToString("N"));
        string dataDir = Path.Combine(root, "data");
        string publicVideoDir = Path.Combine(root, "public-movies");
        string privateVideoDir = Path.Combine(root, "private-movies");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(publicVideoDir);
        Directory.CreateDirectory(privateVideoDir);

        string publicVideo = Path.Combine(publicVideoDir, "Interstellar.2014.mkv");
        string privateVideo = Path.Combine(privateVideoDir, "SECRET-999.mp4");
        await File.WriteAllBytesAsync(publicVideo, new byte[2048]);
        await File.WriteAllBytesAsync(privateVideo, new byte[2048]);

        try {
            await DatabaseUpgradeRunner.InitializeFreshAsync(root);
            string dbPath = Path.Combine(dataDir, "LocalMediaManager.db");

            var libService = new LibraryWorkflowService(dbPath);
            // Attempting to mark non-MovieTmdb libraries (Standard / Local / Folder) as public must be safely forced to false!
            LibraryMutationResult privLib = await libService.CreateLibraryAsync(new LibraryCommand(
                "PrivateJAV", null, true, [new LibraryFolderCommand(privateVideoDir)],
                LibraryType: "Standard", IsPublicSpace: true));
            string localDir = Path.Combine(root, "local-misc");
            Directory.CreateDirectory(localDir);
            LibraryMutationResult localLib = await libService.CreateLibraryAsync(new LibraryCommand(
                "LocalMisc", null, true, [new LibraryFolderCommand(localDir)],
                LibraryType: "Local", IsPublicSpace: true));
            LibraryMutationResult pubLib = await libService.CreateLibraryAsync(new LibraryCommand(
                "PublicCinema", "院线电影", true, [new LibraryFolderCommand(publicVideoDir)],
                LibraryType: "MovieTmdb", IsPublicSpace: true));

            IReadOnlyList<LibraryDto> libraries = await ProductReader.ReadLibrariesAsync(dbPath);
            LibraryDto readPriv = Assert.Single(libraries, l => l.Id == privLib.Id);
            LibraryDto readLocal = Assert.Single(libraries, l => l.Id == localLib.Id);
            LibraryDto readPub = Assert.Single(libraries, l => l.Id == pubLib.Id);
            Assert.Equal("Standard", readPriv.LibraryType);
            Assert.False(readPriv.IsPublicSpace);
            Assert.Equal("Local", readLocal.LibraryType);
            Assert.False(readLocal.IsPublicSpace);
            Assert.Equal("MovieTmdb", readPub.LibraryType);
            Assert.True(readPub.IsPublicSpace);

            long privMovieId, pubMovieId, privActorId, pubActorId, privImgId, pubImgId;
            await using (var conn = new SqliteConnection($"Data Source={dbPath}")) {
                await conn.OpenAsync();
                privMovieId = await InsertLongAsync(conn, """
                    INSERT INTO Movies(Code,Title,SortTitle,DurationSeconds,IsScraped,ScrapeStatus,ProviderRating,CreatedAt,UpdatedAt)
                    VALUES('SECRET-999','Secret Private Title','Secret Private Title',3600,1,'complete',9.9,'2026-01-01','2026-01-01');
                    SELECT last_insert_rowid();
                    """);
                pubMovieId = await InsertLongAsync(conn, """
                    INSERT INTO Movies(Code,Title,OriginalTitle,SortTitle,ReleaseDate,DurationSeconds,IsScraped,ScrapeStatus,ProviderRating,CreatedAt,UpdatedAt)
                    VALUES('','星际穿越','Interstellar','星际穿越','2014-11-12',10140,1,'complete',9.4,'2026-01-02','2026-01-02');
                    SELECT last_insert_rowid();
                    """);
                await ExecuteAsync(conn, $"""
                    INSERT INTO MediaFiles(MovieId,LibraryId,FilePath,NormalizedPath,FileName,Extension,FileSize,MediaType,SourceType,IsPrimary,ExistsState,ResolutionWidth,ResolutionHeight,DurationSeconds,CreatedAt,UpdatedAt)
                    VALUES({privMovieId},{privLib.Id},$privPath,$privNorm,'SECRET-999.mp4','.mp4',2048,'Video','LocalStorage',1,'Present',1920,1080,3600,'2026-01-01','2026-01-01'),
                          ({pubMovieId},{pubLib.Id},$pubPath,$pubNorm,'Interstellar.2014.mkv','.mkv',2048,'Video','LocalStorage',1,'Present',3840,2160,10140,'2026-01-02','2026-01-02');
                    """,
                    ("$privPath", privateVideo), ("$privNorm", privateVideo.ToLowerInvariant()),
                    ("$pubPath", publicVideo), ("$pubNorm", publicVideo.ToLowerInvariant()));

                privActorId = await InsertLongAsync(conn, "INSERT INTO Actors(Name,NormalizedName,CreatedAt,UpdatedAt) VALUES('Private Actress','PRIVATE ACTRESS','2026-01-01','2026-01-01'); SELECT last_insert_rowid();");
                pubActorId = await InsertLongAsync(conn, "INSERT INTO Actors(Name,NormalizedName,Source,CreatedAt,UpdatedAt) VALUES('马修·麦康纳','马修·麦康纳','Douban','2026-01-02','2026-01-02'); SELECT last_insert_rowid();");
                await ExecuteAsync(conn, $"INSERT INTO MovieActors(MovieId,ActorId,RoleName,SortOrder) VALUES({privMovieId},{privActorId},'',0),({pubMovieId},{pubActorId},'',0);");

                privImgId = await InsertLongAsync(conn, $"INSERT INTO Images(MovieId,ImageType,FilePath,IsPrimary,ValidationStatus,CreatedAt,UpdatedAt) VALUES({privMovieId},'Poster','/tmp/priv.jpg',1,'Valid','2026-01-01','2026-01-01'); SELECT last_insert_rowid();");
                pubImgId = await InsertLongAsync(conn, $"INSERT INTO Images(MovieId,ImageType,FilePath,IsPrimary,ValidationStatus,CreatedAt,UpdatedAt) VALUES({pubMovieId},'Poster','/tmp/pub.jpg',1,'Valid','2026-01-02','2026-01-02'); SELECT last_insert_rowid();");
            }

            var publicCinema = new PublicCinemaService(dbPath);
            Assert.True(await publicCinema.HasEnabledPublicLibraryAsync());
            Assert.Equal(1, await publicCinema.CountPublicMoviesAsync());

            Assert.False(await publicCinema.IsPublicMovieAsync(privMovieId));
            Assert.True(await publicCinema.IsPublicMovieAsync(pubMovieId));
            Assert.False(await publicCinema.IsPublicActorAsync(privActorId));
            Assert.True(await publicCinema.IsPublicActorAsync(pubActorId));
            Assert.False(await publicCinema.IsPublicImageAssetAsync(privImgId));
            Assert.True(await publicCinema.IsPublicImageAssetAsync(pubImgId));

            PublicCinemaMoviePageDto page = await publicCinema.ListMoviesAsync(null, null, null, null, null, "rating", 1, 24);
            Assert.Equal(1, page.Total);
            PublicCinemaMovieCardDto card = Assert.Single(page.Items);
            Assert.Equal(pubMovieId, card.Id);
            Assert.Equal("星际穿越", card.Title);
            Assert.Equal("4K", card.ResolutionLabel);
            Assert.True(card.Playable);

            Assert.Null(await publicCinema.GetMovieDetailAsync(privMovieId));
            PublicCinemaMovieDetailDto? detail = await publicCinema.GetMovieDetailAsync(pubMovieId);
            Assert.NotNull(detail);
            Assert.Equal("Interstellar", detail!.OriginalTitle);
            Assert.Single(detail.Actors);
            Assert.Equal("马修·麦康纳", detail.Actors[0].Name);

            IReadOnlyList<PublicCinemaActorDto> actors = await publicCinema.ListActorsAsync();
            Assert.Single(actors);
            Assert.Equal(pubActorId, actors[0].Id);

            Assert.Null(await publicCinema.ResolvePlayablePublicFileAsync(privMovieId, null));
            PublicCinemaPlayableFile? playable = await publicCinema.ResolvePlayablePublicFileAsync(pubMovieId, null);
            Assert.NotNull(playable);
            Assert.Equal(publicVideo, playable!.FilePath);

            // Extension ping in camouflage mode must report real public cinema count (1) and zero deletedCount/JavBus URLs.
            var providerSettings = new MetadataProviderSettingsService(dbPath);
            var ext = new ExtensionIntegrationService(dbPath, providerSettings, new AmaneConfigSyncService(dbPath, null, providerSettings));
            ExtensionPingDto ping = await ext.ReadPingAsync("3.7.3", "测试V5", CancellationToken.None, camouflageActive: true, publicCinemaMovieCount: 1);
            Assert.True(ping.CamouflageActive);
            Assert.Equal(1, ping.MovieCount);
            Assert.Equal(0, ping.DeletedCount);
            Assert.Equal(string.Empty, ping.JavBusBaseUrl);

            // Reverse isolation: unlocked private-space default views MUST hide public-space movies & cinema actors,
            // while explicitly passing pubLib.Id still exposes them for library management.
            MediaPageDto defaultWall = await ProductReader.AdvancedSearchAsync(
                dbPath, "http://127.0.0.1:47831", "", null, null, null, null, null, null, null, null,
                0, "all", "all", "all", "all", null, "newest", 50, 0);
            Assert.Single(defaultWall.Items);
            Assert.Equal(privMovieId, defaultWall.Items[0].DataId);

            MediaPageDto explicitPubWall = await ProductReader.AdvancedSearchAsync(
                dbPath, "http://127.0.0.1:47831", "", null, null, null, null, null, null, null, null,
                0, "all", "all", "all", "all", pubLib.Id, "newest", 50, 0);
            Assert.Single(explicitPubWall.Items);
            Assert.Equal(pubMovieId, explicitPubWall.Items[0].DataId);

            EntityPageDto privateActors = await ProductReader.ReadEntitiesPageAsync(
                dbPath, "http://127.0.0.1:47831", "actors", "", "count", 50, 0, libraryId: null);
            Assert.Single(privateActors.Items);
            Assert.Equal(privActorId, privateActors.Items[0].Id);

            DashboardDto dashboard = await ProductReader.ReadDashboardAsync(dbPath, "http://127.0.0.1:47831", null);
            Assert.Equal(1, dashboard.MovieCount);
            Assert.Equal(1, dashboard.ActorCount);
            Assert.Equal(2, dashboard.LibraryCount);

            // SetLibraryPublicSpaceAsync rejects Standard and Local libraries, and toggles MovieTmdb library cleanly.
            await Assert.ThrowsAsync<InvalidOperationException>(() => libService.SetLibraryPublicSpaceAsync(privLib.Id, true));
            await Assert.ThrowsAsync<InvalidOperationException>(() => libService.SetLibraryPublicSpaceAsync(localLib.Id, true));
            LibraryMutationResult toggledOff = await libService.SetLibraryPublicSpaceAsync(pubLib.Id, false);
            Assert.True(toggledOff.Changed);
            Assert.False(await publicCinema.HasEnabledPublicLibraryAsync());

            // Cinema subtitle search helpers support non-code movie title + year matching.
            Assert.Equal("Interstellar 2014", SubtitleCatSyncService.BuildCinemaSubtitleQuery("星际穿越", "Interstellar", "2014-11-12"));
            Assert.Equal("霸王别姬 1993", SubtitleCatSyncService.BuildCinemaSubtitleQuery("霸王别姬", null, "1993-01-01"));
            var subMatches = SubtitleCatSyncService.ParseCinemaSearchResultsHtml(
                """<a href="subs/123/Interstellar.2014.1080p.BluRay.html">Interstellar 2014 BluRay</a><a href="subs/999/RandomMovie.html">Random Movie</a>""",
                "Interstellar 2014");
            Assert.Single(subMatches);
            Assert.Contains("Interstellar.2014", subMatches[0].DetailUrl);
        } finally {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static async Task<long> InsertLongAsync(SqliteConnection conn, string sql)
    {
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    private static async Task ExecuteAsync(SqliteConnection conn, string sql, params (string Name, object Value)[] parms)
    {
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        foreach ((string n, object v) in parms) cmd.Parameters.AddWithValueSafe(n, v);
        await cmd.ExecuteNonQueryAsync();
    }

    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK) {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    };

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
