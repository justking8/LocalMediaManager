using LocalMediaManager.Bridge;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LocalMediaManager.Bridge.Tests;

public sealed class DevBatch375Tests : IDisposable
{
    private readonly string tempDir = Path.Combine(Path.GetTempPath(), "lmm-375-tests-" + Guid.NewGuid().ToString("N"));
    private readonly string dataRoot;
    private readonly string dbPath;

    public DevBatch375Tests()
    {
        dataRoot = Path.Combine(tempDir, "dataRoot");
        dbPath = Path.Combine(dataRoot, "data", "LocalMediaManager.db");
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
    }

    private async Task<SqliteConnection> InitAndOpenAsync()
    {
        await DatabaseUpgradeRunner.InitializeFreshAsync(dataRoot);
        var conn = new SqliteConnection(new SqliteConnectionStringBuilder {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWrite,
            Cache = SqliteCacheMode.Private,
        }.ToString());
        await conn.OpenAsync();
        return conn;
    }

    [Fact]
    public void ActorNameSanitizer_RescuesConfirmedRealActressesAndBlocksAmateurHandles()
    {
        // Rescued real actresses verified across JavBus / AVBase / gfriends / Wikipedia
        string[] realActresses = [
            "新妻ゆうか", "新妻優香", "岡崎美女",
            "@YOU", "＠YOU", "＠ＹＯＵ", "M@MI", "Ｍ＠ＭＩ", "橘@ハム", "橘＠ハム",
            "@Alinya", "@yano_purple", "＠Mana", "@LISA", "@なつ", "K@ira",
            "ラビニア ミロソビッチ", "イワノビッチ",
            "てんしちゃん", "マスクお姉さん", "りんごちゃん", "巨乳丸杏",
            "朝倉琴美(人妻斬り)", "青山愛 (熟女)", "相川真琴 ( 熟女倶楽部)", "空海(黒ギャル)",
            "永瀬双葉（仮）", "佐久間ルイ（自称）",
        ];
        foreach (string name in realActresses) {
            Assert.False(ActorNameSanitizer.IsAmateurPersonaName(name), $"Real actress falsely flagged: {name}");
        }

        // Parenthetical genre/provisional labels strip down to clean stage names
        Assert.Equal("朝倉琴美", ActorNameSanitizer.NormalizeIncomingActorName("朝倉琴美(人妻斬り)"));
        Assert.Equal("青山愛", ActorNameSanitizer.NormalizeIncomingActorName("青山愛 (熟女)"));
        Assert.Equal("空海", ActorNameSanitizer.NormalizeIncomingActorName("空海(黒ギャル)"));
        Assert.Equal("永瀬双葉", ActorNameSanitizer.NormalizeIncomingActorName("永瀬双葉（仮）"));
        // Real alias parenthetical stays intact
        Assert.Equal("美谷朱音（美谷朱里）", ActorNameSanitizer.NormalizeIncomingActorName("美谷朱音（美谷朱里）"));

        // True amateur handles stay blocked (including newly audited JavBus leaks)
        string[] amateurHandles = [
            "小林さん", "ひなちゃん", "さつきさん 27歳 結婚5年目 専業主婦",
            "まり(22)@新宿", "あい @渋谷", "淫ビッチちゃん", "極上ロリ美ビッチJD",
            "新妻さん", "新妻のゆり", "淫乱新妻", "新妻",
            "れいちゃん(20歳)", "ゆきちゃん（仮）", "七海（仮）",
            "友里さん(", "みちるちゃん(", "カオリさん(仮名)", "A子さん", "Sさん", "RUNAさん", "〇菜さん",
        ];
        foreach (string name in amateurHandles) {
            Assert.True(ActorNameSanitizer.IsAmateurPersonaName(name), $"Amateur handle leaked: {name}");
        }

        // Honorific base extraction works for real full-name actresses + さん, rejects short surnames/kana
        Assert.True(ActorNameSanitizer.TryExtractHonorificBaseForKnownActor("美咲かんなさん", out string base1));
        Assert.Equal("美咲かんな", base1);
        Assert.False(ActorNameSanitizer.TryExtractHonorificBaseForKnownActor("小林さん", out _));
        Assert.False(ActorNameSanitizer.TryExtractHonorificBaseForKnownActor("かんなさん", out _));
    }

    [Fact]
    public void MergeActorNamesWithSkipped_TracksAmateurHandlesAndPreventsFalseCacheBypass()
    {
        IReadOnlyList<string> merged = CompositeMetadataProvider.MergeActorNamesWithSkipped(
            ["小林さん", "朝倉琴美(人妻斬り)"],
            ["ひなちゃん"],
            null,
            out IReadOnlyList<string> skipped);
        Assert.Equal(["朝倉琴美"], merged);
        Assert.Equal(["小林さん", "ひなちゃん"], skipped);

        var metadataWithOnlyAmateurActor = new ProviderMetadata(
            "Amane", "JNT-121", "JNT-121", "Real Title", "Plot", "Dir", "Studio", "Pub", "Series",
            7200, "2026-07-13", "https://example.com", ["标签A", "标签B"], [],
            [new("Poster", "https://a/p.jpg"), new("Fanart", "https://a/f.jpg"), new("Preview", "https://a/v.jpg")],
            Rating: 8.5m) {
            SkippedAmateurActors = ["小林さん"],
        };

        // Multi-provider routing still sees Actors missing so fallback providers get a chance
        Assert.Contains("Actors", MetadataCompletenessPolicy.MissingFields(metadataWithOnlyAmateurActor));
        // Amane cache-bypass treats skipped amateur actors as satisfied so it does not loop force-refresh
        Assert.False(MetadataCompletenessPolicy.HasCompletableGap(metadataWithOnlyAmateurActor, treatSkippedAmateurActorsAsSatisfied: true));
    }

    [Fact]
    public async Task TagCatalog_ExcludesPublicCinemaGenresAndProtectsCustomTagsFromOverwrite()
    {
        await using SqliteConnection conn = await InitAndOpenAsync();
        string now = DateTimeOffset.UtcNow.ToString("O");
        await using (var cmd = conn.CreateCommand()) {
            cmd.CommandText = $"""
                INSERT INTO Libraries(Id, Name, LibraryType, IsEnabled, IsTmdbMovie, IsPublicSpace, CreatedAt, UpdatedAt)
                VALUES (1, '私密库', 'Standard', 1, 0, 0, '{now}', '{now}'),
                       (2, '院线电影', 'Local', 1, 1, 1, '{now}', '{now}');

                INSERT INTO Movies(Id, Code, Title, ImportedAt, CreatedAt, UpdatedAt)
                VALUES (10, 'SSIS-001', '私密片', '{now}', '{now}', '{now}'),
                       (20, '', '勇者行动', '{now}', '{now}', '{now}');

                INSERT INTO MediaFiles(MovieId, LibraryId, FilePath, NormalizedPath, FileName, MediaType, IsPrimary, ExistsState, CreatedAt, UpdatedAt)
                VALUES (10, 1, 'C:\priv\SSIS-001.mp4', 'c:\priv\ssis-001.mp4', 'SSIS-001.mp4', 'Video', 1, 'Present', '{now}', '{now}'),
                       (20, 2, 'C:\pub\ActOfValor.mp4', 'c:\pub\actofvalor.mp4', 'ActOfValor.mp4', 'Video', 1, 'Present', '{now}', '{now}');

                INSERT INTO Genres(Id, Name, NormalizedName)
                VALUES (101, '戲劇', '戲劇'),
                       (102, '剧情', '剧情');
                INSERT INTO MovieGenres(MovieId, GenreId) VALUES (10, 101), (20, 102);

                INSERT INTO TagCategories(Id, Name, NormalizedName, SortOrder, IsSystem, CreatedAt, UpdatedAt)
                VALUES (50, '自定义行为测试', '自定义行为测试', 1, 0, '{now}', '{now}');
                INSERT INTO Tags(Id, Name, NormalizedName, Source, CategoryId, CreatedAt, UpdatedAt)
                VALUES (201, '剧情', '剧情', 'User', 50, '{now}', '{now}'),
                       (202, '未分类手动', '未分类手动', 'User', NULL, '{now}', '{now}'),
                       (203, '戲劇', '戲劇', 'NFO', NULL, '{now}', '{now}'),
                       (204, '劇情', '劇情', 'NFO', NULL, '{now}', '{now}');
                INSERT INTO MovieTags(MovieId, TagId, CreatedAt) VALUES (10, 201, '{now}'), (10, 203, '{now}'), (10, 204, '{now}');
                """;
            await cmd.ExecuteNonQueryAsync();
        }

        var service = new TagCatalogService(dbPath);
        TagDuplicatePreviewDto preview = await service.PreviewDuplicateTagsAsync();

        // Synced genre #102「剧情」belongs exclusively to public cinema library -> MUST NOT pair with private #101「戲劇」!
        Assert.DoesNotContain(preview.Groups, g => g.Scope == "synced" && g.Items.Any(i => i.Id == 102));
        // Uncategorized Source='User' tag #202 MUST NOT appear in NFO pool!
        Assert.DoesNotContain(preview.Groups, g => g.Scope == "nfo" && g.Items.Any(i => i.Id == 202));

        // CrossMerge merging two NFO tags into name "剧情" MUST NOT silently overwrite categorized custom tag #201!
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CrossMergeAsync(new TagCrossMergeCommand(
                [new TagMergeSourceRef("tag", 203), new TagMergeSourceRef("tag", 204)],
                "tag",
                "剧情",
                null)));
        Assert.Contains("自定义标签", ex.Message);
    }

    [Fact]
    public async Task SmartOrganization_LabelsOptionalOnlyMissingFieldsAndExcludesPublicCinema()
    {
        await using SqliteConnection conn = await InitAndOpenAsync();
        string now = DateTimeOffset.UtcNow.ToString("O");
        string dummyVideo = Path.Combine(tempDir, "SSIS-777.mp4");
        string dummyPoster = Path.Combine(tempDir, "poster.jpg");
        string dummyFanart = Path.Combine(tempDir, "fanart.jpg");
        string dummyNfo = Path.Combine(tempDir, "SSIS-777.nfo");
        File.WriteAllText(dummyVideo, "v");
        File.WriteAllText(dummyPoster, "p");
        File.WriteAllText(dummyFanart, "f");
        File.WriteAllText(dummyNfo, "<movie/>");

        await using (var cmd = conn.CreateCommand()) {
            cmd.CommandText = $"""
                INSERT INTO Libraries(Id, Name, LibraryType, IsEnabled, IsTmdbMovie, IsPublicSpace, CreatedAt, UpdatedAt)
                VALUES (1, '私密标准库', 'Standard', 1, 0, 0, '{now}', '{now}'),
                       (2, '院线电影', 'Local', 1, 1, 1, '{now}', '{now}');

                INSERT INTO Movies(Id, Code, Title, ReleaseDate, IsScraped, NfoPath, ImportedAt, CreatedAt, UpdatedAt)
                VALUES (10, 'SSIS-777', '完整核心仅缺导演', '2026-01-01', 1, $nfo, '{now}', '{now}', '{now}'),
                       (20, '', '公开院线无图测试', '2026-01-01', 1, '', '{now}', '{now}', '{now}');

                INSERT INTO MediaFiles(MovieId, LibraryId, FilePath, NormalizedPath, FileName, MediaType, IsPrimary, ExistsState, CreatedAt, UpdatedAt)
                VALUES (10, 1, $vid, lower($vid), 'SSIS-777.mp4', 'Video', 1, 'Present', '{now}', '{now}'),
                       (20, 2, $vid, lower($vid), 'Cinema.mp4', 'Video', 1, 'Present', '{now}', '{now}');

                INSERT INTO Actors(Id, Name, NormalizedName, CreatedAt, UpdatedAt) VALUES (1, '河北彩伽', '河北彩伽', '{now}', '{now}');
                INSERT INTO MovieActors(MovieId, ActorId, RoleName, SortOrder) VALUES (10, 1, '', 0);
                INSERT INTO Studios(Id, Name, NormalizedName) VALUES (1, 'S1', 'S1');
                INSERT INTO MovieStudios(MovieId, StudioId, RelationType) VALUES (10, 1, 'Studio');
                INSERT INTO Genres(Id, Name, NormalizedName) VALUES (1, '单人', '单人');
                INSERT INTO MovieGenres(MovieId, GenreId) VALUES (10, 1);
                INSERT INTO Images(MovieId, ImageType, FilePath, CreatedAt, UpdatedAt)
                VALUES (10, 'Poster', $poster, '{now}', '{now}'),
                       (10, 'Fanart', $fanart, '{now}', '{now}');
                INSERT INTO AppSettings(Key, ValueJson, ValueType, UpdatedAt)
                VALUES ('metadataHealth.enabledFields', '["code","title","releaseDate","studio","actors","officialTags","poster","fanart","nfo","director","userTags"]', 'json', '{now}');
                """;
            cmd.Parameters.AddWithValueSafe("$nfo", dummyNfo);
            cmd.Parameters.AddWithValueSafe("$vid", dummyVideo);
            cmd.Parameters.AddWithValueSafe("$poster", dummyPoster);
            cmd.Parameters.AddWithValueSafe("$fanart", dummyFanart);
            await cmd.ExecuteNonQueryAsync();
        }

        SmartOrganizationReader.Invalidate(dbPath);
        SmartOrganizationReportDto report = await SmartOrganizationReader.ReadAsync(dbPath, null, 100, forceRefresh: true);

        // Movie 10 only lacks optional "director" (and legacy "userTags" was ignored) -> Title must be "缺少可选信息"
        SmartOrganizationIssueDto? metaIssue = report.Issues.FirstOrDefault(i => i.Category == "metadata" && i.MovieId == 10);
        Assert.NotNull(metaIssue);
        Assert.Equal("缺少可选信息", metaIssue!.Title);
        Assert.DoesNotContain("我的标签", metaIssue.MissingFields ?? []);

        // Public cinema movie 20 must NOT leak into private missing-images issues
        Assert.DoesNotContain(report.Issues, i => i.MovieId == 20);
    }

    [Fact]
    public async Task ProductReader_ProjectsCardActorsAndSpecBadges_AndDisplaySettingsRoundTrip()
    {
        await using SqliteConnection conn = await InitAndOpenAsync();
        string now = DateTimeOffset.UtcNow.ToString("O");
        await using (var cmd = conn.CreateCommand()) {
            cmd.CommandText = $"""
                INSERT INTO Libraries(Id, Name, LibraryType, IsEnabled, IsPublicSpace, CreatedAt, UpdatedAt)
                VALUES (1, '标准库', 'Standard', 1, 0, '{now}', '{now}'),
                       (2, '普通本地库', 'Local', 1, 0, '{now}', '{now}');

                INSERT INTO Movies(Id, Code, Title, ReleaseDate, ImportedAt, CreatedAt, UpdatedAt)
                VALUES (10, 'SSIS-862', '测试片', '2026-12-28', '{now}', '{now}', '{now}'),
                       (11, '', '冲绳旅行_4K.mp4', '2026-12-20', '{now}', '{now}', '{now}'),
                       (12, 'IPZZ-354', '破解片', '2026-12-21', '{now}', '{now}', '{now}');

                INSERT INTO MediaFiles(MovieId, LibraryId, FilePath, NormalizedPath, FileName, MediaType, IsPrimary, ExistsState, ResolutionWidth, ResolutionHeight, CreatedAt, UpdatedAt)
                VALUES (10, 1, 'C:\std\SSIS-862-UC-4K.mp4', 'c:\std\ssis-862-uc-4k.mp4', 'SSIS-862-UC-4K.mp4', 'Video', 1, 'Present', 3840, 2160, '{now}', '{now}'),
                       (11, 2, 'C:\loc\trip_4k.mp4', 'c:\loc\trip_4k.mp4', 'trip_4k.mp4', 'Video', 1, 'Present', 3840, 2160, '{now}', '{now}'),
                       (12, 1, 'C:\std\IPZZ-354-AI破解-1080P.mp4', 'c:\std\ipzz-354-ai破解-1080p.mp4', 'IPZZ-354-AI破解-1080P.mp4', 'Video', 1, 'Present', 1920, 1080, '{now}', '{now}');

                INSERT INTO Actors(Id, Name, NormalizedName, CreatedAt, UpdatedAt)
                VALUES (1, '河北彩伽', '河北彩伽', '{now}', '{now}'),
                       (2, '瀬戸環奈', '瀬戸環奈', '{now}', '{now}');
                INSERT INTO MovieActors(MovieId, ActorId, RoleName, SortOrder)
                VALUES (10, 1, '', 0), (10, 2, '', 1);
                """;
            await cmd.ExecuteNonQueryAsync();
        }

        IReadOnlyList<MediaCardDto> cards = await ProductReader.ReadCardsByIdsAsync(dbPath, "http://127.0.0.1:47831", [10, 11, 12]);
        MediaCardDto stdCard = Assert.Single(cards, c => c.DataId == 10);
        Assert.Equal("河北彩伽、瀬戸環奈", stdCard.Actors);
        Assert.Equal("无码", stdCard.MosaicEdition);
        Assert.True(stdCard.HasChineseSubtitle);
        Assert.Equal("4K", stdCard.ResolutionLabel);

        MediaCardDto localCard = Assert.Single(cards, c => c.DataId == 11);
        Assert.Null(localCard.MosaicEdition);
        Assert.Equal("4K", localCard.ResolutionLabel);

        MediaCardDto crackedCard = Assert.Single(cards, c => c.DataId == 12);
        Assert.Equal("破解", crackedCard.MosaicEdition);
        Assert.Equal("1080P", crackedCard.ResolutionLabel);

        // MovieWallDisplay settings round-trip for ShowCardBadges & ShowCardActors
        var mediaStorage = new MediaStoragePathResolver(dbPath, tempDir);
        var coordinator = new SettingsSaveCoordinator(
            dbPath,
            tempDir,
            Path.Combine(tempDir, "legacy.db"),
            new MetadataProviderSettingsService(dbPath),
            new NfoService(dbPath, mediaStorage),
            new PlaybackSettingsService(dbPath, Path.Combine(tempDir, "legacy.db")));
        UnifiedSettingsDto initial = await coordinator.ReadAsync();
        Assert.True(initial.MovieWallDisplay.ShowCardBadges);
        Assert.True(initial.MovieWallDisplay.ShowCardActors);

        UnifiedSettingsDto updated = initial with {
            MovieWallDisplay = initial.MovieWallDisplay with {
                ShowCardBadges = false,
                ShowCardActors = false,
            },
        };
        await coordinator.SaveAsync(updated, createMissingMediaStorageRoot: true);
        UnifiedSettingsDto reloaded = await coordinator.ReadAsync();
        Assert.False(reloaded.MovieWallDisplay.ShowCardBadges);
        Assert.False(reloaded.MovieWallDisplay.ShowCardActors);
    }

    [Fact]
    public void Crawl4AiWebEnrich_SupportsCrossSite3DsvrDsvrAliasMatching()
    {
        Assert.True(Crawl4AiWebEnrichService.CodesEquivalent("3DSVR-1532", "DSVR-1532"));
        Assert.True(Crawl4AiWebEnrichService.CodesEquivalent("DSVR-1532", "3DSVR-1532"));
        Assert.True(Crawl4AiWebEnrichService.IsRelevantGalleryPreviewUrl("https://cdn.example.com/dsvr1532/01.jpg", "3DSVR-1532"));
    }

    [Fact]
    public async Task ManualUncensoredAndCrackedTags_AlignAcrossBackfillCardsAndPublicIsolation()
    {
        await using SqliteConnection conn = await InitAndOpenAsync();
        string now = DateTimeOffset.UtcNow.ToString("O");
        await using (var cmd = conn.CreateCommand()) {
            cmd.CommandText = $"""
                INSERT INTO Libraries(Id, Name, LibraryType, IsEnabled, IsTmdbMovie, IsPublicSpace, CreatedAt, UpdatedAt)
                VALUES (1, '标准库', 'Standard', 1, 0, 0, '{now}', '{now}'),
                       (2, '普通本地库', 'Local', 1, 0, 0, '{now}', '{now}'),
                       (3, '院线电影', 'Local', 1, 1, 1, '{now}', '{now}');

                INSERT INTO Movies(Id, Code, Title, IsScraped, ImportedAt, CreatedAt, UpdatedAt)
                VALUES (10, 'SSIS-101', '手工无修正标准片', 1, '{now}', '{now}', '{now}'),
                       (11, 'SSIS-102', '手工破解标准片', 1, '{now}', '{now}', '{now}'),
                       (12, '', '普通本地手工无码', 0, '{now}', '{now}', '{now}'),
                       (13, '', '星际穿越.中字', 1, '{now}', '{now}', '{now}');

                INSERT INTO MediaFiles(MovieId, LibraryId, FilePath, NormalizedPath, FileName, MediaType, IsPrimary, ExistsState, CreatedAt, UpdatedAt)
                VALUES (10, 1, 'C:\std\SSIS-101.mp4', 'c:\std\ssis-101.mp4', 'SSIS-101.mp4', 'Video', 1, 'Present', '{now}', '{now}'),
                       (11, 1, 'C:\std\SSIS-102.mp4', 'c:\std\ssis-102.mp4', 'SSIS-102.mp4', 'Video', 1, 'Present', '{now}', '{now}'),
                       (12, 2, 'C:\loc\local_clip.mp4', 'c:\loc\local_clip.mp4', 'local_clip.mp4', 'Video', 1, 'Present', '{now}', '{now}'),
                       (13, 3, 'C:\pub\Interstellar_中字.mp4', 'c:\pub\interstellar_中字.mp4', 'Interstellar_中字.mp4', 'Video', 1, 'Present', '{now}', '{now}');

                INSERT INTO Tags(Id, Name, NormalizedName, Source, CreatedAt, UpdatedAt)
                VALUES (301, '无修正', '无修正', 'User', '{now}', '{now}'),
                       (302, '破解', '破解', 'User', '{now}', '{now}'),
                       (303, '无码', '无码', 'User', '{now}', '{now}');

                INSERT INTO MovieTags(MovieId, TagId, CreatedAt)
                VALUES (10, 301, '{now}'),
                       (11, 302, '{now}'),
                       (12, 303, '{now}');
                """;
            await cmd.ExecuteNonQueryAsync();
        }

        // 1. Backfill must respect manual 无修正/破解 synonyms (never add 有码) AND skip public cinema movie 13 completely.
        FilenameSuffixBackfillResult backfill = await FilenameSuffixTagService.BackfillAllMoviesAsync(dbPath);
        Assert.Equal(3, backfill.CheckedMovies); // Only movies 10, 11, 12 — cinema movie 13 excluded!

        async Task<List<string>> ReadTagNamesAsync(long movieId)
        {
            var names = new List<string>();
            await using var q = conn.CreateCommand();
            q.CommandText = "SELECT t.Name FROM MovieTags mt JOIN Tags t ON t.Id=mt.TagId WHERE mt.MovieId=$id";
            q.Parameters.AddWithValueSafe("$id", movieId);
            await using var r = await q.ExecuteReaderAsync();
            while (await r.ReadAsync()) names.Add(r.GetString(0));
            return names;
        }

        Assert.DoesNotContain("有码", await ReadTagNamesAsync(10));
        Assert.DoesNotContain("有码", await ReadTagNamesAsync(11));
        Assert.Empty(await ReadTagNamesAsync(13));

        // 2. ProductReader cards recognize 无修正 / 破解 on Standard, manual 无码 on Local, and hide mosaic on Public Cinema.
        IReadOnlyList<MediaCardDto> cards = await ProductReader.ReadCardsByIdsAsync(dbPath, "http://127.0.0.1:47831", [10, 11, 12, 13]);
        Assert.Equal("无码", Assert.Single(cards, c => c.DataId == 10).MosaicEdition);
        Assert.Equal("破解", Assert.Single(cards, c => c.DataId == 11).MosaicEdition);
        Assert.Equal("无码", Assert.Single(cards, c => c.DataId == 12).MosaicEdition);
        Assert.Null(Assert.Single(cards, c => c.DataId == 13).MosaicEdition);
        Assert.True(Assert.Single(cards, c => c.DataId == 13).HasChineseSubtitle);
    }

    [Fact]
    public async Task PreviewImages_SortNaturallyForOriginalFileNamesAndLegacySidecarSourceUrl()
    {
        // Pure comparer checks
        string[] rawNumeric = ["10.jpg", "2.jpg", "18.jpg", "1.jpg", "9.jpg", "11.jpg"];
        string[] sortedNumeric = rawNumeric.OrderBy(n => n, LocalMediaManager.Migration.NaturalFileNameComparer.FileNameInstance).ToArray();
        Assert.Equal(["1.jpg", "2.jpg", "9.jpg", "10.jpg", "11.jpg", "18.jpg"], sortedNumeric);

        string[] rawCode = ["ABC-12.jpg", "ABC-2.jpg", "ABC-1.jpg", "ABC-10.jpg", "ABC-3.jpg"];
        string[] sortedCode = rawCode.OrderBy(n => n, LocalMediaManager.Migration.NaturalFileNameComparer.FileNameInstance).ToArray();
        Assert.Equal(["ABC-1.jpg", "ABC-2.jpg", "ABC-3.jpg", "ABC-10.jpg", "ABC-12.jpg"], sortedCode);

        // End-to-end ImageAssetWorkflow.ReadMovieAssetsAsync check (both out-of-order IDs AND renamed LocalSidecar rows)
        await using SqliteConnection conn = await InitAndOpenAsync();
        string now = DateTimeOffset.UtcNow.ToString("O");
        string imgDir = Path.Combine(tempDir, "imgs");
        Directory.CreateDirectory(imgDir);

        string f1 = Path.Combine(imgDir, "ABC-10.jpg");
        string f2 = Path.Combine(imgDir, "ABC-2.jpg");
        string f3 = Path.Combine(imgDir, "ABC-1.jpg");
        string s1 = Path.Combine(imgDir, "SIDE-001-preview-01.jpg"); // originally 1.jpg
        string s2 = Path.Combine(imgDir, "SIDE-001-preview-02.jpg"); // previously mis-ordered from 10.jpg
        string s3 = Path.Combine(imgDir, "SIDE-001-preview-03.jpg"); // previously mis-ordered from 2.jpg
        foreach (string f in new[] { f1, f2, f3, s1, s2, s3 }) File.WriteAllBytes(f, [0xFF, 0xD8, 0xFF, 0xD9]);

        await using (var cmd = conn.CreateCommand()) {
            cmd.CommandText = $"""
                INSERT INTO Movies(Id, Code, Title, ImportedAt, CreatedAt, UpdatedAt)
                VALUES (100, 'ABC-001', '乱序剧照片', '{now}', '{now}', '{now}'),
                       (101, 'SIDE-001', '历史本地导入片', '{now}', '{now}', '{now}');

                INSERT INTO Images(Id, MovieId, ImageType, FilePath, SourceUrl, SourceProvider, ValidationStatus, IsLocked, IsPrimary, Ownership, CreatedAt, UpdatedAt)
                VALUES (1001, 100, 'Preview', $f1, 'https://img/10.jpg', 'JavBus', 'Valid', 0, 0, 'Provider', '{now}', '{now}'),
                       (1002, 100, 'Preview', $f2, 'https://img/2.jpg',  'JavBus', 'Valid', 0, 0, 'Provider', '{now}', '{now}'),
                       (1003, 100, 'Preview', $f3, 'https://img/1.jpg',  'JavBus', 'Valid', 0, 0, 'Provider', '{now}', '{now}'),
                       (2001, 101, 'Preview', $s1, 'C:\src\extrafanart\1.jpg',  'LocalSidecar/Emby', 'Valid', 0, 0, 'Provider', '{now}', '{now}'),
                       (2002, 101, 'Preview', $s2, 'C:\src\extrafanart\10.jpg', 'LocalSidecar/Emby', 'Valid', 0, 0, 'Provider', '{now}', '{now}'),
                       (2003, 101, 'Preview', $s3, 'C:\src\extrafanart\2.jpg',  'LocalSidecar/Emby', 'Valid', 0, 0, 'Provider', '{now}', '{now}');
                """;
            cmd.Parameters.AddWithValueSafe("$f1", f1);
            cmd.Parameters.AddWithValueSafe("$f2", f2);
            cmd.Parameters.AddWithValueSafe("$f3", f3);
            cmd.Parameters.AddWithValueSafe("$s1", s1);
            cmd.Parameters.AddWithValueSafe("$s2", s2);
            cmd.Parameters.AddWithValueSafe("$s3", s3);
            await cmd.ExecuteNonQueryAsync();
        }

        await using var workflow = new ImageAssetService(dbPath, imgDir);
        IReadOnlyList<ImageAssetDto> assets100 = await workflow.ReadMovieAssetsAsync(100, "http://127.0.0.1:47831");
        Assert.Equal([1003L, 1002L, 1001L], assets100.Select(a => a.Id).ToArray());

        // LocalSidecar rows recover true 1.jpg (2001) -> 2.jpg (2003) -> 10.jpg (2002) order via SourceUrl!
        IReadOnlyList<ImageAssetDto> assets101 = await workflow.ReadMovieAssetsAsync(101, "http://127.0.0.1:47831");
        Assert.Equal([2001L, 2003L, 2002L], assets101.Select(a => a.Id).ToArray());
    }

    [Fact]
    public void LibraryExcludePatterns_PrunesExcludedDirectoriesSafelyBeforeRecursion()
    {
        string root = Path.Combine(tempDir, "lib");
        string[] patterns = ["trailers/*", "2025/未整理/", "temp_skip", "2026/only/*.txt"];

        Assert.True(LibraryWorkflowService.IsDirectoryExcluded(root, Path.Combine(root, "trailers"), patterns));
        Assert.True(LibraryWorkflowService.IsDirectoryExcluded(root, Path.Combine(root, "2025", "未整理"), patterns));
        Assert.True(LibraryWorkflowService.IsDirectoryExcluded(root, Path.Combine(root, "sub", "temp_skip"), patterns));
        // Extension-specific rule under 2026/only/*.txt must NOT prune the whole 2026/only directory!
        Assert.False(LibraryWorkflowService.IsDirectoryExcluded(root, Path.Combine(root, "2026", "only"), patterns));
        Assert.False(LibraryWorkflowService.IsDirectoryExcluded(root, Path.Combine(root, "2025", "正片"), patterns));

        // Trailing-slash pattern also excludes files underneath
        Assert.True(LibraryWorkflowService.IsExcluded(root, Path.Combine(root, "2025", "未整理", "clip.mp4"), patterns));
        Assert.True(LibraryWorkflowService.IsExcluded(root, Path.Combine(root, "trailers", "sub", "pv.mp4"), patterns));
        Assert.False(LibraryWorkflowService.IsExcluded(root, Path.Combine(root, "2026", "only", "movie.mp4"), patterns));
    }

    [Fact]
    public async Task DuplicateCodeConflict_CrossEdition_AndCloudPseudoHash_Guards()
    {
        await using SqliteConnection conn = await InitAndOpenAsync();
        string now = DateTimeOffset.UtcNow.ToString("O");
        string vidDir = Path.Combine(tempDir, "dup-videos");
        Directory.CreateDirectory(vidDir);
        string gg231 = Path.Combine(vidDir, "GG231C.mp4");
        string gg253 = Path.Combine(vidDir, "GG253C.mp4");
        string ssis1 = Path.Combine(vidDir, "SSIS-100.mp4");
        string ssis2 = Path.Combine(vidDir, "SSIS-100-copy.mp4");
        string abwUnc = Path.Combine(vidDir, "ABW-100-U.mp4");
        string abwCen = Path.Combine(vidDir, "ABW-100.mp4");
        foreach (string p in new[] { gg231, gg253, ssis1, ssis2, abwUnc, abwCen }) File.WriteAllBytes(p, [1, 2, 3, 4]);

        await using (var cmd = conn.CreateCommand()) {
            cmd.CommandText = $"""
                INSERT INTO Tasks(Id, TaskType, Status, Stage, Progress, TotalItems, CompletedItems, CreatedAt, UpdatedAt)
                VALUES (1, 'Sync', 'Running', 'WritingMetadata', 80, 1, 0, '{now}', '{now}');

                INSERT INTO Libraries(Id, Name, LibraryType, StorageType, IsEnabled, AvailabilityStatus, CreatedAt, UpdatedAt)
                VALUES (1, '标准库', 'Standard', 'local', 1, 'Online', '{now}', '{now}'),
                       (2, '115网盘库', 'Standard', 'remote_cloud', 1, 'Online', '{now}', '{now}');

                INSERT INTO Movies(Id, Code, Title, IsScraped, DurationSeconds, ImportedAt, CreatedAt, UpdatedAt)
                VALUES (201, 'GG-253', '禁断介護 橘優花', 1, 7740, '{now}', '{now}', '{now}'),
                       (202, 'GG-253', 'GG253C', 0, 0, '{now}', '{now}', '{now}'),
                       (203, 'SSIS-100', '真重复A', 1, 7200, '{now}', '{now}', '{now}'),
                       (204, 'SSIS-100', '真重复B', 1, 7200, '{now}', '{now}', '{now}'),
                       (205, 'ABW-100', '跨版本无码', 1, 7200, '{now}', '{now}', '{now}'),
                       (206, 'ABW-100', '跨版本有码', 1, 7200, '{now}', '{now}', '{now}'),
                       (207, 'CLOUD-001', '网盘片A', 1, 7200, '{now}', '{now}', '{now}'),
                       (208, 'CLOUD-002', '网盘片B', 1, 7200, '{now}', '{now}', '{now}');

                INSERT INTO MediaFiles(Id, MovieId, LibraryId, FilePath, NormalizedPath, FileName, Extension, FileSize, FileHash, MediaType, SourceType, IsPrimary, ExistsState, Edition, CreatedAt, UpdatedAt)
                VALUES (301, 201, 1, $gg231, lower($gg231), 'GG231C.mp4', '.mp4', 1200000000, 'h-201', 'Video', 'Local', 1, 'Present', '字幕', '{now}', '{now}'),
                       (302, 202, 1, $gg253, lower($gg253), 'GG253C.mp4', '.mp4', 1200000000, 'h-202', 'Video', 'Local', 1, 'Present', '字幕', '{now}', '{now}'),
                       (303, 203, 1, $ssis1, lower($ssis1), 'SSIS-100.mp4', '.mp4', 2000000000, 'h-203', 'Video', 'Local', 1, 'Present', '有码', '{now}', '{now}'),
                       (304, 204, 1, $ssis2, lower($ssis2), 'SSIS-100-copy.mp4', '.mp4', 1500000000, 'h-204', 'Video', 'Local', 1, 'Present', '有码', '{now}', '{now}'),
                       (305, 205, 1, $abwUnc, lower($abwUnc), 'ABW-100-U.mp4', '.mp4', 2000000000, 'h-205', 'Video', 'Local', 1, 'Present', '无码', '{now}', '{now}'),
                       (306, 206, 1, $abwCen, lower($abwCen), 'ABW-100.mp4', '.mp4', 1800000000, 'h-206', 'Video', 'Local', 1, 'Present', '有码', '{now}', '{now}'),
                       (307, 207, 2, '/115/cloud/CLOUD-001.mp4', '/115/cloud/cloud-001.mp4', 'CLOUD-001.mp4', '.mp4', 1288490188, 'cloud-v1:1288490188', 'Video', 'RemoteCloud', 1, 'Present', '有码', '{now}', '{now}'),
                       (308, 208, 2, '/115/cloud/CLOUD-002.mp4', '/115/cloud/cloud-002.mp4', 'CLOUD-002.mp4', '.mp4', 1288490188, 'cloud-v1:1288490188', 'Video', 'RemoteCloud', 1, 'Present', '有码', '{now}', '{now}');
                """;
            cmd.Parameters.AddWithValueSafe("$gg231", gg231);
            cmd.Parameters.AddWithValueSafe("$gg253", gg253);
            cmd.Parameters.AddWithValueSafe("$ssis1", ssis1);
            cmd.Parameters.AddWithValueSafe("$ssis2", ssis2);
            cmd.Parameters.AddWithValueSafe("$abwUnc", abwUnc);
            cmd.Parameters.AddWithValueSafe("$abwCen", abwCen);
            await cmd.ExecuteNonQueryAsync();
        }

        string rulesPath = FindRulesPath();
        var extractor = new MovieNumberExtractor(rulesPath);
        DuplicateResultsDto res = await ProductReader.ReadDuplicateResultsAsync(dbPath, "all", 100, extractor: extractor);

        // 1. GG231C.mp4 vs GG253C.mp4 under GG-253 MUST flag HasCodeConflict and forbid auto-delete on ALL items!
        DuplicateGroupDto ggGroup = Assert.Single(res.Groups, g => g.Rule == "code" && g.Key == "GG-253");
        Assert.True(ggGroup.HasCodeConflict);
        Assert.Contains("GG-231", ggGroup.ConflictWarning ?? "");
        Assert.Contains("GG-253", ggGroup.ConflictWarning ?? "");
        Assert.All(ggGroup.Items, item => Assert.False(item.AutoSelectForDelete));

        // 2. Normal true duplicate still auto-selects non-keep item for delete.
        DuplicateGroupDto ssisGroup = Assert.Single(res.Groups, g => g.Rule == "code" && g.Key == "SSIS-100");
        Assert.False(ssisGroup.HasCodeConflict);
        Assert.False(ssisGroup.HasCrossEdition);
        Assert.Single(ssisGroup.Items, item => item.AutoSelectForDelete);

        // 3. Cross-edition group (uncensored vs censored) MUST NOT auto-select delete.
        DuplicateGroupDto abwGroup = Assert.Single(res.Groups, g => g.Rule == "code" && g.Key == "ABW-100");
        Assert.False(abwGroup.HasCodeConflict);
        Assert.True(abwGroup.HasCrossEdition);
        Assert.All(abwGroup.Items, item => Assert.False(item.AutoSelectForDelete));

        // 4. Cloud pseudo-hash cloud-v1:{size} MUST NEVER be grouped as a Hash duplicate!
        Assert.DoesNotContain(res.Groups, g => g.Rule == "hash");

        // 5. DuplicateOrganizerWorkflowService.PreviewAsync emits high-risk warning for GG231C vs GG253C.
        var perm = new WindowsPermanentFileDeletion(dbPath, tempDir, new MediaStoragePathResolver(dbPath, tempDir, Path.Combine(tempDir, "storage")));
        var safeDelete = new SafeDeleteWorkflowService(dbPath, new ProductWriter(dbPath), new TaskLogService(dbPath), permanentFiles: perm, orphanImageRoot: tempDir);
        var dupWorkflow = new DuplicateOrganizerWorkflowService(dbPath, safeDelete);
        DuplicateDeletePreview preview = await dupWorkflow.PreviewAsync(new([new("code:GG-253", 201, [201, 202])]));
        Assert.Contains(preview.Warnings, w => w.Contains("高危提醒", StringComparison.Ordinal) && w.Contains("GG-231", StringComparison.Ordinal) && w.Contains("GG-253", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CodeChangeRebindCleanup_SearchGhostFix_AndDeleteExternalIdCleanup()
    {
        await using SqliteConnection conn = await InitAndOpenAsync();
        string now = DateTimeOffset.UtcNow.ToString("O");
        string vidPath = Path.Combine(tempDir, "GG231C.mp4");
        File.WriteAllBytes(vidPath, [1, 2, 3]);
        string oldPoster = Path.Combine(tempDir, "GG-253-poster.jpg");
        string oldFanart = Path.Combine(tempDir, "GG-253-fanart.jpg");
        string localShot = Path.Combine(tempDir, "GG231C-screenshot-01.jpg");
        string newPoster = Path.Combine(tempDir, "GG-231-poster.jpg");
        string oldNfo = Path.Combine(tempDir, "GG-253", "GG-253.nfo");
        string newNfo = Path.Combine(tempDir, "GG-231", "GG-231.nfo");
        Directory.CreateDirectory(Path.GetDirectoryName(oldNfo)!);
        Directory.CreateDirectory(Path.GetDirectoryName(newNfo)!);
        foreach (string p in new[] { oldPoster, oldFanart, localShot, newPoster }) File.WriteAllBytes(p, [0xFF, 0xD8, 0xFF, 0xD9]);
        File.WriteAllText(oldNfo, "<movie><id>GG-253</id></movie>");
        File.WriteAllText(newNfo, "<movie><id>GG-231</id></movie>");

        await using (var cmd = conn.CreateCommand()) {
            cmd.CommandText = $"""
                INSERT INTO Tasks(Id, TaskType, Status, Stage, Progress, TotalItems, CompletedItems, CreatedAt, UpdatedAt)
                VALUES (1, 'Sync', 'Running', 'WritingMetadata', 80, 1, 0, '{now}', '{now}');

                INSERT INTO Libraries(Id, Name, LibraryType, StorageType, IsEnabled, AvailabilityStatus, CreatedAt, UpdatedAt)
                VALUES (1, '标准库', 'Standard', 'local', 1, 'Online', '{now}', '{now}');

                INSERT INTO Movies(Id, Code, Title, OriginalTitle, Description, ReleaseDate, DurationSeconds, ProviderRating, NfoPath, IsScraped, ImportedAt, CreatedAt, UpdatedAt)
                VALUES (301, 'GG-253', '禁断介護 橘優花', 'GG-253 禁断介護', '旧片GG-253简介', '2013-11-21', 7740, 8.5, $oldNfo, 1, '{now}', '{now}', '{now}');

                INSERT INTO MediaFiles(Id, MovieId, LibraryId, FilePath, NormalizedPath, FileName, Extension, FileSize, MediaType, SourceType, IsPrimary, ExistsState, CreatedAt, UpdatedAt)
                VALUES (401, 301, 1, $vidPath, lower($vidPath), 'GG231C.mp4', '.mp4', 1200000000, 'Video', 'Local', 1, 'Present', '{now}', '{now}');

                INSERT INTO UserMovieState(MovieId, IsFavorite, UserRating, HasUserRating, PlayCount, Notes, UpdatedAt)
                VALUES (301, 1, 5, 1, 3, '用户备注保留', '{now}');

                INSERT INTO Tags(Id, Name, NormalizedName, Source, CreatedAt, UpdatedAt)
                VALUES (501, '收藏必看', '收藏必看', 'User', '{now}', '{now}');
                INSERT INTO MovieTags(MovieId, TagId, CreatedAt) VALUES (301, 501, '{now}');

                INSERT INTO Series(Id, Name, NormalizedName) VALUES (601, '禁断介護', '禁断介護');
                INSERT INTO MovieSeries(MovieId, SeriesId, SortOrder) VALUES (301, 601, 0);

                INSERT INTO ExternalIds(EntityType, EntityId, Provider, ExternalId)
                VALUES ('Movie', 301, 'JavBus', 'GG-253'),
                       ('Movie', 301, 'JavBus:url', 'https://www.javbus.com/GG-253');

                INSERT INTO NfoDocuments(MovieId, FilePath, Ownership, IsLocked, EncodingName, SourceProvider, CreatedAt, UpdatedAt)
                VALUES (301, $oldNfo, 'LMM', 0, 'utf-8', 'JavBus', '{now}', '{now}');

                INSERT INTO Images(Id, MovieId, ImageType, FilePath, ValidationStatus, IsLocked, IsPrimary, Ownership, CreatedAt, UpdatedAt)
                VALUES (701, 301, 'Poster', $oldPoster, 'Valid', 0, 1, 'Provider', '{now}', '{now}'),
                       (702, 301, 'Fanart', $oldFanart, 'Valid', 0, 0, 'Provider', '{now}', '{now}'),
                       (703, 301, 'Screenshot', $localShot, 'Valid', 0, 0, 'Generated', '{now}', '{now}');

                INSERT INTO ImageCacheEntries(MovieId, SourceImagePath, CachePath, CacheKind, Width, Height, FileSize, CreatedAt, LastAccessedAt)
                VALUES (301, $oldPoster, $oldPoster || '.cache.webp', 'Card', 300, 420, 100, '{now}', '{now}');
                """;
            cmd.Parameters.AddWithValueSafe("$oldNfo", oldNfo);
            cmd.Parameters.AddWithValueSafe("$vidPath", vidPath);
            cmd.Parameters.AddWithValueSafe("$oldPoster", oldPoster);
            cmd.Parameters.AddWithValueSafe("$oldFanart", oldFanart);
            cmd.Parameters.AddWithValueSafe("$localShot", localShot);
            await cmd.ExecuteNonQueryAsync();
        }

        // Rebind 301 from GG-253 -> GG-231 (new movie has NO series and NO description!)
        var writer = new MetadataWriteService(dbPath);
        var syncMovie = new SyncMovie(301, "GG-231", "禁断介護 橘優花", "旧片GG-253简介", "2013-11-21", 7740, vidPath, oldNfo);
        var newMetadata = new ProviderMetadata(
            Provider: "JavBus",
            ExternalId: "GG-231",
            Code: "GG-231",
            Title: "巨乳ギャルカーウォッシュ",
            Description: null,
            Director: null,
            Studio: "Glory Quest",
            Publisher: null,
            Series: null,
            DurationSeconds: 7200,
            ReleaseDate: "2013-08-19",
            WebUrl: "https://www.javbus.com/GG-231",
            Genres: ["巨乳"],
            Actors: ["新演员A"],
            Images: []);
        var savedImages = new[] { new SavedImage("Poster", newPoster, "https://img/gg231.jpg", 4, true, 800, 538, "image/jpeg", "hash-gg231", "Provider", false, "JavBus") };
        await writer.ApplyAsync(1, syncMovie, newMetadata, new PreparedFiles(savedImages, newNfo, [newPoster, newNfo]), overwrite: true, CancellationToken.None, forceUpdateCode: true, rebindIdentity: true);

        // Verify stale artifacts are GONE while user assets & local screenshot remain intact!
        await using (var check = conn.CreateCommand()) {
            check.CommandText = "SELECT Code, Title, COALESCE(OriginalTitle,''), COALESCE(Description,''), COALESCE(NfoPath,'') FROM Movies WHERE Id=301";
            await using var r = await check.ExecuteReaderAsync();
            Assert.True(await r.ReadAsync());
            Assert.Equal("GG-231", r.GetString(0));
            Assert.Equal("巨乳ギャルカーウォッシュ", r.GetString(1));
            Assert.Equal("", r.GetString(2)); // old OriginalTitle cleared!
            Assert.Equal("", r.GetString(3)); // old Description cleared!
            Assert.Equal(newNfo, r.GetString(4));
        }
        await using (var c = conn.CreateCommand()) {
            c.CommandText = "SELECT COUNT(*) FROM ExternalIds WHERE EntityType='Movie' AND EntityId=301 AND ExternalId LIKE '%GG-253%'";
            Assert.Equal(0L, Convert.ToInt64(await c.ExecuteScalarAsync()));
            c.CommandText = "SELECT COUNT(*) FROM ExternalIds WHERE EntityType='Movie' AND EntityId=301 AND ExternalId LIKE '%GG-231%'";
            Assert.Equal(2L, Convert.ToInt64(await c.ExecuteScalarAsync()));
            c.CommandText = "SELECT COUNT(*) FROM NfoDocuments WHERE MovieId=301 AND FilePath LIKE '%GG-253%'";
            Assert.Equal(0L, Convert.ToInt64(await c.ExecuteScalarAsync()));
            c.CommandText = "SELECT COUNT(*) FROM MovieSeries WHERE MovieId=301";
            Assert.Equal(0L, Convert.ToInt64(await c.ExecuteScalarAsync()));
            c.CommandText = "SELECT COUNT(*) FROM Images WHERE MovieId=301 AND ImageType IN ('Poster','Fanart') AND FilePath LIKE '%GG-253%'";
            Assert.Equal(0L, Convert.ToInt64(await c.ExecuteScalarAsync()));
            c.CommandText = "SELECT COUNT(*) FROM Images WHERE MovieId=301 AND ImageType='Screenshot'";
            Assert.Equal(1L, Convert.ToInt64(await c.ExecuteScalarAsync())); // local screenshot preserved!
            c.CommandText = "SELECT COUNT(*) FROM ImageCacheEntries WHERE MovieId=301";
            Assert.Equal(0L, Convert.ToInt64(await c.ExecuteScalarAsync()));
            c.CommandText = "SELECT IsFavorite, UserRating, Notes FROM UserMovieState WHERE MovieId=301";
            await using var ur = await c.ExecuteReaderAsync();
            Assert.True(await ur.ReadAsync());
            Assert.Equal(1L, ur.GetInt64(0));
            Assert.Equal(5d, ur.GetDouble(1));
            Assert.Equal("用户备注保留", ur.GetString(2));
        }

        // Even if an old legacy NfoDocuments row still existed from before upgrade, searching "GG-253" MUST NOT match 301!
        await using (var ghost = conn.CreateCommand()) {
            ghost.CommandText = $"INSERT INTO NfoDocuments(MovieId, FilePath, Ownership, IsLocked, EncodingName, CreatedAt, UpdatedAt) VALUES(301, $oldNfo, 'User', 1, 'utf-8', '{now}', '{now}')";
            ghost.Parameters.AddWithValueSafe("$oldNfo", oldNfo);
            await ghost.ExecuteNonQueryAsync();
        }
        MediaPageDto advSearch = await ProductReader.AdvancedSearchAsync(dbPath, "http://127.0.0.1:47831", "GG-253", null, null, null, null, null, null, null, null, 0, "all", "all", "all", "all", null, "newest", 24, 0);
        Assert.DoesNotContain(advSearch.Items, item => item.DataId == 301);
        GlobalSearchDto globalSearch = await ProductReader.SearchAsync(dbPath, "http://127.0.0.1:47831", "GG-253", 20);
        Assert.DoesNotContain(globalSearch.Movies, item => item.DataId == 301);

        // Deleting a movie MUST clean up non-FK ExternalIds (zero orphans)!
        var productWriter = new ProductWriter(dbPath);
        await using (SqliteTransaction delTx = conn.BeginTransaction()) {
            await productWriter.DeleteMovieInTransactionAsync(301, null, conn, delTx);
            await delTx.CommitAsync();
        }
        await using (var extCheck = conn.CreateCommand()) {
            extCheck.CommandText = "SELECT COUNT(*) FROM ExternalIds WHERE EntityType='Movie' AND EntityId=301";
            Assert.Equal(0L, Convert.ToInt64(await extCheck.ExecuteScalarAsync()));
        }
    }

    [Fact]
    public async Task MediaResolution_LocalOnlyQuery_ObservedReport_AndAllTierLabels()
    {
        await using SqliteConnection conn = await InitAndOpenAsync();
        string now = DateTimeOffset.UtcNow.ToString("O");
        string localDir = Path.Combine(tempDir, "res-local");
        Directory.CreateDirectory(localDir);
        string localFile = Path.Combine(localDir, "TEST-001.mp4");
        File.WriteAllBytes(localFile, [1, 2, 3, 4]);

        await using (var cmd = conn.CreateCommand()) {
            cmd.CommandText = $"""
                INSERT INTO Tasks(Id, TaskType, Status, Stage, Progress, TotalItems, CompletedItems, CreatedAt, UpdatedAt)
                VALUES (1, 'Sync', 'Running', 'WritingMetadata', 80, 1, 0, '{now}', '{now}');

                INSERT INTO Libraries(Id, Name, LibraryType, StorageType, IsEnabled, AvailabilityStatus, CreatedAt, UpdatedAt)
                VALUES (1, '本地库', 'Standard', 'local', 1, 'Online', '{now}', '{now}'),
                       (2, '网盘库', 'Standard', 'remote_cloud', 1, 'Online', '{now}', '{now}'),
                       (3, '挂载库', 'Standard', 'cloud_mount', 1, 'Online', '{now}', '{now}');

                INSERT INTO Movies(Id, Code, Title, ImportedAt, CreatedAt, UpdatedAt)
                VALUES (401, 'TEST-001', '本地未探测', '{now}', '{now}', '{now}'),
                       (402, 'TEST-002', '网盘未探测', '{now}', '{now}', '{now}'),
                       (403, 'TEST-003', '挂载未探测', '{now}', '{now}', '{now}'),
                       (404, 'TEST-004', '标清片', '{now}', '{now}', '{now}');

                INSERT INTO MediaFiles(Id, MovieId, LibraryId, FilePath, NormalizedPath, FileName, Extension, FileSize, ResolutionWidth, ResolutionHeight, MediaType, SourceType, IsPrimary, ExistsState, CreatedAt, UpdatedAt)
                VALUES (501, 401, 1, $localFile, lower($localFile), 'TEST-001.mp4', '.mp4', 1000000, 0, 0, 'Video', 'Local', 1, 'Present', '{now}', '{now}'),
                       (502, 402, 2, '/115/res/TEST-002.mp4', '/115/res/test-002.mp4', 'TEST-002.mp4', '.mp4', 1000000, 0, 0, 'Video', 'RemoteCloud', 1, 'Present', '{now}', '{now}'),
                       (503, 403, 3, '/mnt/cloud/TEST-003.mp4', '/mnt/cloud/test-003.mp4', 'TEST-003.mp4', '.mp4', 1000000, 0, 0, 'Video', 'Local', 1, 'Present', '{now}', '{now}'),
                       (504, 404, 1, $localFile || '.sd.mp4', lower($localFile || '.sd.mp4'), 'TEST-004-SD.mp4', '.mp4', 1000000, 854, 480, 'Video', 'Local', 1, 'Present', '{now}', '{now}');
                """;
            cmd.Parameters.AddWithValueSafe("$localFile", localFile);
            await cmd.ExecuteNonQueryAsync();
        }

        // 1. Local-only resolution backfill MUST strictly exclude remote_cloud AND cloud_mount!
        var locator = new FfmpegLocator(dbPath, tempDir);
        var resSvc = new MediaResolutionScanTaskService(dbPath, locator, new FfmpegPluginSettingsService(dbPath), new TaskLogService(dbPath));
        var pending = await resSvc.QueryPendingLocalFilesAsync(null, CancellationToken.None);
        Assert.Single(pending);
        Assert.Equal(501L, pending[0].MediaFileId);

        // 2. HTML5 player observed resolution fills missing cloud file once, and NEVER overwrites existing values.
        var remoteConn = new RemoteConnectionService(dbPath, new MetadataProviderSettingsService(dbPath));
        var streams = new RemoteMediaStreamService(dbPath, remoteConn, new MetadataProviderSettingsService(dbPath), new ResourceAccessTicketService(), "http://127.0.0.1:47831");
        var probeSvc = new MediaProbeService(dbPath, locator, new FfmpegPluginSettingsService(dbPath), streams);
        ObservedResolutionResult first = await probeSvc.RecordObservedResolutionAsync(402, new(502, 1920, 1080, 5400));
        Assert.True(first.Updated);
        ObservedResolutionResult second = await probeSvc.RecordObservedResolutionAsync(402, new(502, 1280, 720, 5400));
        Assert.False(second.Updated);

        // 3. Card display labels cover 1080P & 标清 cleanly.
        MediaPageDto page = await ProductReader.AdvancedSearchAsync(dbPath, "http://127.0.0.1:47831", "", null, null, null, null, null, null, null, null, 0, "all", "all", "all", "all", null, "newest", 24, 0);
        Assert.Equal("1080P", Assert.Single(page.Items, i => i.DataId == 402).ResolutionLabel);
        Assert.Equal("标清", Assert.Single(page.Items, i => i.DataId == 404).ResolutionLabel);
    }

    [Fact]
    public async Task TasksPage_NullJsonPayloadFields_AndSiblingParsers_DoNotThrow()
    {
        await using SqliteConnection conn = await InitAndOpenAsync();
        string now = DateTimeOffset.UtcNow.ToString("O");

        await using (var cmd = conn.CreateCommand()) {
            cmd.CommandText = """
                INSERT INTO Tasks(Id, TaskType, Status, Stage, Progress, TotalItems, CompletedItems, PayloadJson, ResultSummary, CreatedAt, UpdatedAt)
                VALUES
                  (101, 'MediaResolutionScan', 'Completed', 'Completed', 100, 10, 10, '{"LibraryId":null,"TriggeredByUpgrade":true,"LocalOnly":true}', '扫描完成', $now, $now),
                  (102, 'Sync', 'Completed', 'Completed', 100, 1, 1, '{"MovieId":null,"Options":{"LibraryId":null}}', '完成', $now, $now),
                  (103, 'ActorProfileComplete', 'Completed', 'Completed', 100, 1, 1, '{"Search":null}', '完成', $now, $now),
                  (104, 'VisualDuplicateVerify', 'Completed', 'Completed', 100, 1, 1, '[]', '完成', $now, $now);
                """;
            cmd.Parameters.AddWithValueSafe("$now", now);
            await cmd.ExecuteNonQueryAsync();
        }

        TaskPageDto tasksPage = await ProductReader.ReadTasksPageAsync(dbPath, 50, 0, "all", null, CancellationToken.None);
        Assert.Equal(4, tasksPage.Items.Count);
        TaskDto resTask = Assert.Single(tasksPage.Items, t => t.Id == 101);
        Assert.Equal("本地视频清晰度扫描", resTask.Name);
        Assert.Null(resTask.LibraryId);
        Assert.Equal("演员信息补全", Assert.Single(tasksPage.Items, t => t.Id == 103).Name);

        // Sibling JSON parsers: null/string numeric fields must never throw InvalidOperationException.
        VideoStreamProbeInfo? nullStream = MediaResolutionScanTaskService.ParseFfprobeStreamJson("""{"streams":[{"width":null,"height":"1080"}]}""");
        Assert.Null(nullStream);

        using var openListDoc = System.Text.Json.JsonDocument.Parse("""{"content":[{"name":"a.mp4","size":null,"is_dir":false}],"total":null}""");
        RemoteDirectoryPage parsedRemote = OpenListStorageProvider.ParseList(openListDoc.RootElement, "/", 1, 50, false);
        Assert.Single(parsedRemote.Entries);
        Assert.Equal(0L, parsedRemote.Entries[0].Size);
    }

    [Fact]
    public async Task EntryPointConsistency_MetadataOverview_ActorIssues_AndOfflineResolutionMarker()
    {
        await using SqliteConnection conn = await InitAndOpenAsync();
        string now = DateTimeOffset.UtcNow.ToString("O");

        await using (var cmd = conn.CreateCommand()) {
            cmd.CommandText = """
                INSERT INTO Libraries(Id, Name, LibraryType, StorageType, IsEnabled, AvailabilityStatus, IsTmdbMovie, IsPublicSpace, CreatedAt, UpdatedAt)
                VALUES
                  (1, '标准本地库', 'Standard', 'local', 1, 'Offline', 0, 0, $now, $now),
                  (2, '院线电影', 'Local', 'local', 1, 'Online', 1, 1, $now, $now);

                INSERT INTO Movies(Id, Code, Title, ImportedAt, CreatedAt, UpdatedAt)
                VALUES
                  (601, 'CONS-001', '标准片', $now, $now, $now),
                  (602, '', '公开院线缺失片', $now, $now, $now);

                INSERT INTO MediaFiles(Id, MovieId, LibraryId, FilePath, NormalizedPath, FileName, Extension, FileSize, ResolutionWidth, ResolutionHeight, MediaType, SourceType, IsPrimary, ExistsState, CreatedAt, UpdatedAt)
                VALUES
                  (701, 601, 1, '/media-roots/std/CONS-001.mp4', '/media-roots/std/cons-001.mp4', 'CONS-001.mp4', '.mp4', 1000000, 0, 0, 'Video', 'Local', 1, 'Present', $now, $now),
                  (702, 602, 2, '/media-roots/cinema/missing.mkv', '/media-roots/cinema/missing.mkv', 'missing.mkv', '.mkv', 1000000, 0, 0, 'Video', 'Local', 1, 'Missing', $now, $now);

                INSERT INTO Actors(Id, Name, NormalizedName, Source, CreatedAt, UpdatedAt)
                VALUES
                  (801, '三上悠亜', '三上悠亜', 'Provider', $now, $now),
                  (802, '克里斯托弗·诺兰', '克里斯托弗·诺兰', 'douban', $now, $now),
                  (803, '公开库影人', '公开库影人', 'Provider', $now, $now);

                INSERT INTO MovieActors(MovieId, ActorId) VALUES (601, 801), (602, 802), (602, 803);
                """;
            cmd.Parameters.AddWithValueSafe("$now", now);
            await cmd.ExecuteNonQueryAsync();
        }

        // 1. Data Center Overview MUST exclude public/cinema missing video files (aligns 1:1 with SmartOrganization).
        ProductReader.InvalidateReadCache();
        MetadataOverviewDto overview = await ProductReader.ReadMetadataOverviewAsync(dbPath);
        Assert.Equal(1L, overview.TotalMovies);
        Assert.Equal(0L, overview.MissingFiles);

        // 2. Data Center ActorProfileIssues MUST exclude cinema (Source='douban') & public-only library actors
        //    (aligns 1:1 with Actors page & ActorProfileProviderService).
        IReadOnlyList<MaintenanceIssueDto> actorIssues = await MaintenanceReader.ReadActorProfileIssuesAsync(dbPath);
        MaintenanceIssueDto onlyIssue = Assert.Single(actorIssues);
        Assert.Equal(801L, onlyIssue.ActorId);

        // 3. Offline local library with missing resolutions MUST NOT permanently burn UpgradeMarkerKey!
        string fakeBin = Path.Combine(tempDir, "fake-ffmpeg");
        Directory.CreateDirectory(fakeBin);
        string fakeProbe = Path.Combine(fakeBin, OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
        File.WriteAllText(fakeProbe, "");
        string fakeFfmpeg = Path.Combine(fakeBin, OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg");
        File.WriteAllText(fakeFfmpeg, "");
        var ffmpegSettings = new FfmpegPluginSettingsService(dbPath);
        await ffmpegSettings.SaveAsync(new FfmpegPluginSettingsDto(
            ExecutablePath: fakeFfmpeg, ParallelCount: 1, AutoScreenshotAfterLocalImport: false,
            SkipWhenScreenshotsExist: true, CandidateCount: 8, RetainedCount: 4, MaximumAttempts: 8,
            SkipStartValue: 0, SkipStartUnit: "Percent", SkipEndValue: 0, SkipEndUnit: "Percent",
            FilterNoPerson: false, FilterBlackFrames: false, FilterDarkFrames: false, FilterBlurredFrames: false,
            FilterDuplicateFrames: false, Enabled: true));
        var resSvc = new MediaResolutionScanTaskService(dbPath, new FfmpegLocator(dbPath, fakeBin), ffmpegSettings, new TaskLogService(dbPath));
        bool started = await resSvc.EnsureOneTimeUpgradeScanAsync(CancellationToken.None);
        Assert.False(started);

        await using var checkMarker = conn.CreateCommand();
        checkMarker.CommandText = "SELECT COUNT(*) FROM AppSettings WHERE Key=$k";
        checkMarker.Parameters.AddWithValueSafe("$k", MediaResolutionScanTaskService.UpgradeMarkerKey);
        Assert.Equal(0L, Convert.ToInt64(await checkMarker.ExecuteScalarAsync()));
    }

    [Fact]
    public async Task CrossAudit_P0AndP1_Guards_RebindProtection_Tags_AndVerticalResolution()
    {
        await using SqliteConnection conn = await InitAndOpenAsync();
        string now = DateTimeOffset.UtcNow.ToString("O");
        var extractor = new MovieNumberExtractor(FindRulesPath());

        // 1. P2-07: Vertical 1080x1920 MUST classify as 1080P (NOT 2K), and 720x1280 as 720P (NOT 1080P).
        Assert.Equal((3, "1080P"), ProductReader.ClassifyCardResolution(1080, 1920, ""));
        Assert.Equal((2, "720P"), ProductReader.ClassifyCardResolution(720, 1280, ""));
        Assert.Equal((5, "4K"), ProductReader.ClassifyCardResolution(2160, 3840, ""));
        Assert.Equal((1, "标清"), ProductReader.ClassifyCardResolution(0, 0, "DEMO-001-480P.mp4"));

        // 2. P0-1: Visual duplicate guard MUST detect cross-edition (uncensored vs censored) even when codes match!
        var visualItems = new VisualDuplicateItemDto[] {
            new(1, 11, "ABW-100", "ABW-100", "ABW-100.mp4", "/v/ABW-100.mp4", 1000, 1920, 1080, 3600, 2000, "标准库", "Local", "有码", 0, false, "建议保留", []),
            new(2, 12, "ABW-100", "ABW-100", "ABW-100-U.mp4", "/v/ABW-100-U.mp4", 1000, 1920, 1080, 3600, 2000, "标准库", "Local", "无码", 0, false, "候选清理", []),
        };
        (bool visConflict, bool visCross, string? visWarn) = VisualDuplicateService.DetectVisualGroupGuards(visualItems, null, extractor);
        Assert.False(visConflict);
        Assert.True(visCross);
        Assert.Contains("不同版本", visWarn ?? "");

        // 3. P0-2 + P1-02 + P1-06 + P1-07 + P1-08: DB-backed regression checks.
        string fileA = Path.Combine(tempDir, "GG231C.mp4");
        string fileB = Path.Combine(tempDir, "GG253C.mp4");
        string sidecarPoster = Path.Combine(tempDir, "sidecar-poster.jpg");
        string scrapedPoster = Path.Combine(tempDir, "scraped-poster.jpg");
        File.WriteAllBytes(fileA, [1, 2, 3, 4]);
        File.WriteAllBytes(fileB, [5, 6, 7, 8]);
        File.WriteAllBytes(sidecarPoster, [0xFF, 0xD8, 0xFF, 0xD9]);
        File.WriteAllBytes(scrapedPoster, [0xFF, 0xD8, 0xFF, 0xD9]);

        await using (var cmd = conn.CreateCommand()) {
            cmd.CommandText = """
                INSERT INTO Libraries(Id, Name, LibraryType, StorageType, IsEnabled, AvailabilityStatus, IsTmdbMovie, IsPublicSpace, CreatedAt, UpdatedAt)
                VALUES
                  (1, '标准库', 'Standard', 'local', 1, 'Online', 0, 0, $now, $now),
                  (2, '院线电影', 'Local', 'local', 1, 'Online', 1, 1, $now, $now);

                INSERT INTO Movies(Id, Code, Title, OriginalTitle, IsScraped, ImportedAt, CreatedAt, UpdatedAt)
                VALUES
                  (901, 'GG-253', '旧标题GG253', '旧原标题', 1, $now, $now, $now),
                  (902, 'GG-253', '另一部GG253', '另一部原标题', 1, $now, $now, $now),
                  (903, '', '公开院线双文件', NULL, 1, $now, $now, $now);

                INSERT INTO MediaFiles(Id, MovieId, LibraryId, FilePath, NormalizedPath, FileName, Extension, FileSize, MediaType, SourceType, IsPrimary, ExistsState, Edition, CreatedAt, UpdatedAt)
                VALUES
                  (911, 901, 1, $fileA, lower($fileA), 'GG231C.mp4', '.mp4', 1000, 'Video', 'Local', 1, 'Present', '有码', $now, $now),
                  (912, 902, 1, $fileB, lower($fileB), 'GG253C.mp4', '.mp4', 1000, 'Video', 'Local', 1, 'Present', '有码', $now, $now),
                  (913, 903, 2, '/cinema/a.mkv', '/cinema/a.mkv', 'a.mkv', '.mkv', 1000, 'Video', 'Local', 1, 'Present', '', $now, $now),
                  (914, 903, 2, '/cinema/b.mkv', '/cinema/b.mkv', 'b.mkv', '.mkv', 1000, 'Video', 'Local', 0, 'Present', '', $now, $now);

                INSERT INTO Images(MovieId, ImageType, FilePath, ContentType, IsPrimary, IsLocked, Ownership, SourceProvider, CreatedAt, UpdatedAt)
                VALUES
                  (901, 'Poster', $sidecarPoster, 'image/jpeg', 0, 0, 'Provider', 'LocalSidecar/Standard', $now, $now),
                  (901, 'Fanart', $scrapedPoster, 'image/jpeg', 0, 0, 'Provider', 'MetaTube', $now, $now);

                INSERT INTO TagCategories(Id, Name, NormalizedName, SortOrder, IsSystem, CreatedAt, UpdatedAt)
                VALUES (701, '我的风格', '我的风格', 10, 0, $now, $now);
                INSERT INTO Tags(Id, Name, NormalizedName, Source, CategoryId, CreatedAt, UpdatedAt)
                VALUES
                  (711, '制服', '制服', 'User', 701, $now, $now),
                  (712, '水手服A', '水手服A', 'NFO', NULL, $now, $now),
                  (713, '水手服B', '水手服B', 'NFO', NULL, $now, $now);
                """;
            cmd.Parameters.AddWithValueSafe("$now", now);
            cmd.Parameters.AddWithValueSafe("$fileA", fileA);
            cmd.Parameters.AddWithValueSafe("$fileB", fileB);
            cmd.Parameters.AddWithValueSafe("$sidecarPoster", sidecarPoster);
            cmd.Parameters.AddWithValueSafe("$scrapedPoster", scrapedPoster);
            await cmd.ExecuteNonQueryAsync();
        }

        // P0-2: DuplicateOrganizerWorkflowService MUST refuse execution without ConfirmHighRisk when high-risk warning exists.
        var perm = new WindowsPermanentFileDeletion(dbPath, tempDir, new MediaStoragePathResolver(dbPath, tempDir, Path.Combine(tempDir, "storage")));
        var safeDelete = new SafeDeleteWorkflowService(dbPath, new ProductWriter(dbPath), new TaskLogService(dbPath), permanentFiles: perm, orphanImageRoot: tempDir);
        var dupWorkflow = new DuplicateOrganizerWorkflowService(dbPath, safeDelete, extractor);
        DuplicateDeletePreview preview = await dupWorkflow.PreviewAsync(new([new("code:GG-253", 901, [901, 902])]));
        Assert.Contains(preview.Warnings, w => w.Contains("高危提醒", StringComparison.Ordinal));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            dupWorkflow.ExecuteAsync(new([new("code:GG-253", 901, [901, 902])], "permanent", true, preview.ConfirmationToken, true, 1, ConfirmHighRisk: false)));

        // P1-08: Multi-file duplicates MUST exclude public/cinema libraries!
        MultiFileDuplicateResultsDto multiRes = await ProductReader.ReadMultiFileDuplicatesAsync(dbPath, extractor: extractor);
        Assert.DoesNotContain(multiRes.Groups, g => g.MovieId == 903);

        // P1-02: Rebind cleanup MUST preserve LocalSidecar images while removing scraped provider images & clearing unlocked Title.
        await using (var tx = (SqliteTransaction)await conn.BeginTransactionAsync()) {
            await MovieIdentityRebindCleaner.CleanupInTransactionAsync(
                conn, tx, 901, preserveNfoPath: null, clearScrapedMetadataAndImages: true, fallbackTitle: "GG-231");
            await tx.CommitAsync();
        }
        await using (var checkCmd = conn.CreateCommand()) {
            checkCmd.CommandText = "SELECT Title FROM Movies WHERE Id=901";
            Assert.Equal("GG-231", Convert.ToString(await checkCmd.ExecuteScalarAsync()));
            checkCmd.CommandText = "SELECT COUNT(*) FROM Images WHERE MovieId=901 AND SourceProvider LIKE 'LocalSidecar%'";
            Assert.Equal(1L, Convert.ToInt64(await checkCmd.ExecuteScalarAsync()));
            checkCmd.CommandText = "SELECT COUNT(*) FROM Images WHERE MovieId=901 AND SourceProvider='MetaTube'";
            Assert.Equal(0L, Convert.ToInt64(await checkCmd.ExecuteScalarAsync()));
        }

        // P1-06: Old TagCatalogService.MergeAsync MUST NOT silently hijack an already-categorized custom tag.
        var tagSvc = new TagCatalogService(dbPath);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tagSvc.MergeAsync(new([712, 713], "制服", TagCatalogService.UncategorizedCategoryId)));

        // P2-11: Provisional full-width (仮名) is stripped cleanly for confirmed full names.
        Assert.Equal("永瀬双葉", ActorNameSanitizer.NormalizeIncomingActorName("永瀬双葉（仮名）"));
    }

    [Fact]
    public async Task Issue59_ScrapedGenresNeverPolluteSubtitleOrCracked_AndAllConsumersStayAligned()
    {
        await using SqliteConnection conn = await InitAndOpenAsync();
        string now = DateTimeOffset.UtcNow.ToString("O");
        string libRoot = Path.Combine(tempDir, "issue59-lib");
        Directory.CreateDirectory(libRoot);
        string rawFile = Path.Combine(libRoot, "RAW-100.mp4");
        string multiRaw = Path.Combine(libRoot, "MULTI-200.mp4");
        string multiSub = Path.Combine(libRoot, "MULTI-200-C.mp4");
        string nativeUncFile = Path.Combine(libRoot, "UNC-300.mp4");
        string legacyPollutedFile = Path.Combine(libRoot, "OLD-400.mp4");
        string manualSynonymFile = Path.Combine(libRoot, "SYN-500.mp4");
        string disabledFile = Path.Combine(libRoot, "DIS-600.mp4");
        foreach (string f in new[] { rawFile, multiRaw, multiSub, nativeUncFile, legacyPollutedFile, manualSynonymFile, disabledFile })
            File.WriteAllBytes(f, [1, 2, 3, 4]);

        // Pure unit checks: 100% isolated from scraped Genres & no default "有码" when uncertain!
        FileEditionInfo rawEd = FilenameSuffixTagService.DetectFileEdition(
            rawFile, isStandardScraped: true, movieCode: "RAW-100",
            genres: ["字幕", "中字", "破解", "流出", "无码", "无码流出", "单体作品"], checkSidecarSubtitles: false);
        Assert.False(rawEd.HasSubtitle);
        Assert.False(rawEd.IsCracked);
        Assert.False(rawEd.IsUncensored);
        Assert.False(rawEd.IsCensored);
        Assert.Null(rawEd.EditionLabel);

        // Intrinsic uncensored code (e.g. FC2) and explicit filename "有码" still work.
        FileEditionInfo fc2Ed = FilenameSuffixTagService.DetectFileEdition(
            Path.Combine(libRoot, "FC2-PPV-123456.mp4"), isStandardScraped: true, movieCode: "FC2-PPV-123456",
            genres: null, checkSidecarSubtitles: false);
        Assert.True(fc2Ed.IsUncensored);
        Assert.Equal("无码", fc2Ed.EditionLabel);

        FileEditionInfo explicitCenEd = FilenameSuffixTagService.DetectFileEdition(
            Path.Combine(libRoot, "EXP-100-有码.mp4"), isStandardScraped: true, movieCode: "EXP-100",
            genres: null, checkSidecarSubtitles: false);
        Assert.True(explicitCenEd.IsCensored);
        Assert.Equal("有码", explicitCenEd.EditionLabel);

        Assert.True(SubtitleCatSyncService.HasHardcodedSubtitleIndicator("GG231C.mp4"));
        Assert.True(SubtitleCatSyncService.HasHardcodedSubtitleIndicator("ABC-123UC.mp4"));
        Assert.True(SubtitleCatSyncService.HasHardcodedSubtitleIndicator("ABC-123[C].mp4"));
        Assert.False(SubtitleCatSyncService.HasHardcodedSubtitleIndicator("C-2237.mp4"));

        string manualSubOnlyFile = Path.Combine(libRoot, "MAN-700.mp4");
        File.WriteAllBytes(manualSubOnlyFile, [1, 2, 3, 4]);

        await using (var cmd = conn.CreateCommand()) {
            cmd.CommandText = """
                INSERT INTO Libraries(Id, Name, LibraryType, StorageType, IsEnabled, AvailabilityStatus, IsTmdbMovie, IsPublicSpace, CreatedAt, UpdatedAt)
                VALUES
                  (1, '标准库', 'Standard', 'local', 1, 'Online', 0, 0, $now, $now),
                  (2, '停用标准库', 'Standard', 'local', 0, 'Online', 0, 0, $now, $now);

                INSERT INTO Movies(Id, Code, Title, IsScraped, ImportedAt, CreatedAt, UpdatedAt)
                VALUES
                  (101, 'RAW-100', '生肉刮削字幕分类', 1, $now, $now, $now),
                  (102, 'MULTI-200', '同片双文件不串味', 1, $now, $now, $now),
                  (103, 'FC2-PPV-123456', '固有无码厂牌', 1, $now, $now, $now),
                  (104, 'OLD-400', '老库#59误标字幕和破解', 1, $now, $now, $now),
                  (105, 'SYN-500', '手工中字同义标签', 1, $now, $now, $now),
                  (106, 'DIS-600', '停用库影片', 1, $now, $now, $now),
                  (107, 'MAN-700', '纯手工字幕无来源字幕标签', 1, $now, $now, $now);

                INSERT INTO MediaFiles(Id, MovieId, LibraryId, FilePath, NormalizedPath, FileName, Extension, FileSize, MediaType, SourceType, IsPrimary, ExistsState, Edition, CreatedAt, UpdatedAt)
                VALUES
                  (201, 101, 1, $rawFile, lower($rawFile), 'RAW-100.mp4', '.mp4', 1000, 'Video', 'Local', 1, 'Present', '有码 · 字幕', $now, $now),
                  (202, 102, 1, $multiRaw, lower($multiRaw), 'MULTI-200.mp4', '.mp4', 1000, 'Video', 'Local', 1, 'Present', '有码 · 字幕', $now, $now),
                  (203, 102, 1, $multiSub, lower($multiSub), 'MULTI-200-C.mp4', '.mp4', 1000, 'Video', 'Local', 0, 'Present', '有码 · 字幕', $now, $now),
                  (204, 103, 1, $nativeUncFile, lower($nativeUncFile), 'FC2-PPV-123456.mp4', '.mp4', 1000, 'Video', 'Local', 1, 'Present', '', $now, $now),
                  (205, 104, 1, $legacyPollutedFile, lower($legacyPollutedFile), 'OLD-400.mp4', '.mp4', 1000, 'Video', 'Local', 1, 'Present', 'AI-破解 · 字幕', $now, $now),
                  (206, 105, 1, $manualSynonymFile, lower($manualSynonymFile), 'SYN-500.mp4', '.mp4', 1000, 'Video', 'Local', 1, 'Present', '', $now, $now),
                  (207, 106, 2, $disabledFile, lower($disabledFile), 'DIS-600.mp4', '.mp4', 1000, 'Video', 'Local', 1, 'Present', '', $now, $now),
                  (208, 107, 1, $manualSubOnlyFile, lower($manualSubOnlyFile), 'MAN-700.mp4', '.mp4', 1000, 'Video', 'Local', 1, 'Present', '', $now, $now);

                INSERT INTO Genres(Id, Name, NormalizedName)
                VALUES (1, '字幕', '字幕'), (2, '破解', '破解'), (3, '无码', '无码');
                INSERT INTO MovieGenres(MovieId, GenreId)
                VALUES (101, 1), (101, 2), (101, 3), (104, 1), (104, 2);

                INSERT INTO Tags(Id, Name, NormalizedName, Source, CreatedAt, UpdatedAt)
                VALUES
                  (11, '字幕', '字幕', 'User', $now, $now),
                  (12, '中字', '中字', 'User', $now, $now),
                  (13, 'AI-破解', 'ai-破解', 'User', $now, $now);
                INSERT INTO MovieTags(MovieId, TagId, CreatedAt)
                VALUES (104, 11, $now), (104, 13, $now), (105, 12, $now), (107, 11, $now);
                """;
            cmd.Parameters.AddWithValueSafe("$now", now);
            cmd.Parameters.AddWithValueSafe("$rawFile", rawFile);
            cmd.Parameters.AddWithValueSafe("$multiRaw", multiRaw);
            cmd.Parameters.AddWithValueSafe("$multiSub", multiSub);
            cmd.Parameters.AddWithValueSafe("$nativeUncFile", nativeUncFile);
            cmd.Parameters.AddWithValueSafe("$legacyPollutedFile", legacyPollutedFile);
            cmd.Parameters.AddWithValueSafe("$manualSynonymFile", manualSynonymFile);
            cmd.Parameters.AddWithValueSafe("$disabledFile", disabledFile);
            cmd.Parameters.AddWithValueSafe("$manualSubOnlyFile", manualSubOnlyFile);
            await cmd.ExecuteNonQueryAsync();
        }

        // Run backfill: triggers Scheme 1 one-time cleanup + strict no-Genres / no-default-有码 reconciliation.
        await FilenameSuffixTagService.BackfillAllMoviesAsync(dbPath);

        await using (var q = conn.CreateCommand()) {
            // 1. RAW-100: Edition heals to NULL (no defaulted 有码, no 字幕/AI-破解/无码 from scraped Genres!).
            q.CommandText = "SELECT COALESCE(Edition,'') FROM MediaFiles WHERE Id=201";
            Assert.Equal(string.Empty, Convert.ToString(await q.ExecuteScalarAsync()));
            q.CommandText = "SELECT COUNT(*) FROM MovieTags mt JOIN Tags t ON t.Id=mt.TagId WHERE mt.MovieId=101 AND t.Name IN ('字幕','AI-破解','无码','有码')";
            Assert.Equal(0L, Convert.ToInt64(await q.ExecuteScalarAsync()));

            // 2. MULTI-200: raw file stays empty, subbed file stays 字幕 (zero cross-file contamination!).
            q.CommandText = "SELECT COALESCE(Edition,'') FROM MediaFiles WHERE Id=202";
            Assert.Equal(string.Empty, Convert.ToString(await q.ExecuteScalarAsync()));
            q.CommandText = "SELECT Edition FROM MediaFiles WHERE Id=203";
            Assert.Equal("字幕", Convert.ToString(await q.ExecuteScalarAsync()));

            // 3. FC2-PPV-123456: intrinsic uncensored code sets 无码.
            q.CommandText = "SELECT Edition FROM MediaFiles WHERE Id=204";
            Assert.Equal("无码", Convert.ToString(await q.ExecuteScalarAsync()));

            // 4. OLD-400 (Scheme 1 one-time cleanup): polluted MovieTags('字幕') AND MovieTags('AI-破解') removed, Edition healed to empty!
            q.CommandText = "SELECT COALESCE(Edition,'') FROM MediaFiles WHERE Id=205";
            Assert.Equal(string.Empty, Convert.ToString(await q.ExecuteScalarAsync()));
            q.CommandText = "SELECT COUNT(*) FROM MovieTags WHERE MovieId=104 AND TagId IN (11,13)";
            Assert.Equal(0L, Convert.ToInt64(await q.ExecuteScalarAsync()));

            // 5. SYN-500 (manual synonym '中字') & MAN-700 (manual '字幕' with NO scraped subtitle genre): 100% PRESERVED!
            q.CommandText = "SELECT COUNT(*) FROM MovieTags WHERE MovieId=105 AND TagId=12";
            Assert.Equal(1L, Convert.ToInt64(await q.ExecuteScalarAsync()));
            q.CommandText = "SELECT Edition FROM MediaFiles WHERE Id=206";
            Assert.Equal("字幕", Convert.ToString(await q.ExecuteScalarAsync()));
            q.CommandText = "SELECT COUNT(*) FROM MovieTags WHERE MovieId=107 AND TagId=11";
            Assert.Equal(1L, Convert.ToInt64(await q.ExecuteScalarAsync()));
            q.CommandText = "SELECT Edition FROM MediaFiles WHERE Id=208";
            Assert.Equal("字幕", Convert.ToString(await q.ExecuteScalarAsync()));
        }

        // Scheme 1 one-time guarantee: manually re-adding '字幕' to OLD-400 afterward MUST survive subsequent backfills!
        await new ProductWriter(dbPath).UpdateMovieTagsAsync(104, new MovieTagsCommand(AddTagIds: [11]));
        await FilenameSuffixTagService.BackfillAllMoviesAsync(dbPath);
        await using (var q2 = conn.CreateCommand()) {
            q2.CommandText = "SELECT COUNT(*) FROM MovieTags WHERE MovieId=104 AND TagId=11";
            Assert.Equal(1L, Convert.ToInt64(await q2.ExecuteScalarAsync()));
        }

        // 6. Browser extension /api/codes/check: reads real hardcoded subtitle setting & intrinsic uncensored code,
        //    and does NOT mark RAW-100 as HasSubtitle or 无码/破解.
        await MetadataHealthRules.UpdateHardcodedSubtitleMovieIdsAsync(dbPath, [103], hardcoded: true);
        var historySvc = new DeletedMovieHistoryService(dbPath);
        CodeCheckResponseDto checkRes = await historySvc.CheckCodesAsync(["RAW-100", "FC2-PPV-123456"]);
        CodeCheckItemDto rawCheck = Assert.Single(checkRes.Items, i => i.NormalizedCode == "RAW-100");
        CodeCheckItemDto uncCheck = Assert.Single(checkRes.Items, i => i.NormalizedCode == "FC2-PPV-123456");
        Assert.False(rawCheck.HasSubtitle);
        Assert.Null(rawCheck.MosaicEdition); // Unknown indie prefix RAW-100 stays untagged (not blindly defaulted to 有码)
        Assert.True(uncCheck.HasSubtitle);
        Assert.Equal("无码", uncCheck.MosaicEdition);

        // 7. SubtitleCat missing report (once optional subtitle check is enabled): includes RAW-100, excludes SYN-500 (中字 synonym), excludes disabled library DIS-600.
        await MetadataHealthRules.WriteEnabledFieldsAsync(conn, null, MetadataHealthRules.DefaultEnabledFields.Append("subtitle").ToArray());
        var locator = new FfmpegLocator(dbPath, tempDir, searchEnvironmentPath: false);
        var resolver = new MediaStoragePathResolver(dbPath, tempDir, Path.Combine(tempDir, "storage"));
        var videoSubs = new VideoSubtitleService(dbPath, locator, new FfmpegPluginSettingsService(dbPath, locator), new ResourceAccessTicketService(), resolver);
        var subSync = new SubtitleCatSyncService(dbPath, videoSubs, new MetadataProviderSettingsService(dbPath), new TaskLogService(dbPath));
        MissingSubtitlesReportDto report = await subSync.ReadMissingSubtitlesReportAsync(CancellationToken.None);
        Assert.True(report.Enabled);
        Assert.Contains(report.Items, i => i.MovieId == 101);
        Assert.DoesNotContain(report.Items, i => i.MovieId == 105);
        Assert.DoesNotContain(report.Items, i => i.MovieId == 106);
    }

    [Fact]
    public async Task TagAuditFixes_HardcodedCancel_EditorSystemCategory_AndInstantEditionSync()
    {
        await using SqliteConnection conn = await InitAndOpenAsync();
        string now = DateTimeOffset.UtcNow.ToString("O");
        string libRoot = Path.Combine(tempDir, "tag-audit-lib");
        Directory.CreateDirectory(libRoot);
        string rawFile = Path.Combine(libRoot, "TAG-001.mp4");
        string subFile = Path.Combine(libRoot, "TAG-002-C.mp4");
        File.WriteAllBytes(rawFile, [1, 2, 3]);
        File.WriteAllBytes(subFile, [4, 5, 6]);

        await using (var cmd = conn.CreateCommand()) {
            cmd.CommandText = """
                INSERT INTO Libraries(Id, Name, LibraryType, StorageType, IsEnabled, AvailabilityStatus, CreatedAt, UpdatedAt)
                VALUES (1, '标准库', 'Standard', 'local', 1, 'Online', $now, $now);

                INSERT INTO Movies(Id, Code, Title, IsScraped, ImportedAt, CreatedAt, UpdatedAt)
                VALUES
                  (1, 'TAG-001', '测试生肉片', 1, $now, $now, $now),
                  (2, 'TAG-002', '测试带C后缀片', 1, $now, $now, $now);

                INSERT INTO MediaFiles(Id, MovieId, LibraryId, FilePath, NormalizedPath, FileName, Extension, FileSize, MediaType, SourceType, IsPrimary, ExistsState, Edition, CreatedAt, UpdatedAt)
                VALUES
                  (11, 1, 1, $rawFile, lower($rawFile), 'TAG-001.mp4', '.mp4', 3, 'Video', 'Local', 1, 'Present', NULL, $now, $now),
                  (12, 2, 1, $subFile, lower($subFile), 'TAG-002-C.mp4', '.mp4', 3, 'Video', 'Local', 1, 'Present', '字幕', $now, $now);

                -- Seed a misplaced non-rating custom tag inside the locked system '评分' category to verify rescue
                INSERT INTO Tags(Id, Name, NormalizedName, Source, CategoryId, CreatedAt, UpdatedAt)
                VALUES (901, '误落评分标签', '误落评分标签', 'User', (SELECT Id FROM TagCategories WHERE IsSystem=1 LIMIT 1), $now, $now);
                """;
            cmd.Parameters.AddWithValueSafe("$now", now);
            cmd.Parameters.AddWithValueSafe("$rawFile", rawFile);
            cmd.Parameters.AddWithValueSafe("$subFile", subFile);
            await cmd.ExecuteNonQueryAsync();
        }

        // Bug 1: Mark hardcoded subtitle -> attaches '字幕' & sets Edition='字幕'; cancel -> removes '字幕' & clears Edition on raw file,
        //        while keeping '字幕' on TAG-002-C.mp4 (which has real -C suffix)!
        await MetadataHealthRules.UpdateHardcodedSubtitleMovieIdsAsync(dbPath, [1, 2], hardcoded: true);
        await using (var q = conn.CreateCommand()) {
            q.CommandText = "SELECT COUNT(*) FROM MovieTags mt JOIN Tags t ON t.Id=mt.TagId WHERE mt.MovieId=1 AND t.Name='字幕'";
            Assert.Equal(1L, Convert.ToInt64(await q.ExecuteScalarAsync()));
            q.CommandText = "SELECT Edition FROM MediaFiles WHERE Id=11";
            Assert.Equal("字幕", Convert.ToString(await q.ExecuteScalarAsync()));
        }
        await MetadataHealthRules.UpdateHardcodedSubtitleMovieIdsAsync(dbPath, [1, 2], hardcoded: false);
        await using (var q = conn.CreateCommand()) {
            q.CommandText = "SELECT COUNT(*) FROM MovieTags mt JOIN Tags t ON t.Id=mt.TagId WHERE mt.MovieId=1 AND t.Name='字幕'";
            Assert.Equal(0L, Convert.ToInt64(await q.ExecuteScalarAsync()));
            q.CommandText = "SELECT COALESCE(Edition,'') FROM MediaFiles WHERE Id=11";
            Assert.Equal(string.Empty, Convert.ToString(await q.ExecuteScalarAsync()));
            // TAG-002-C.mp4 keeps its real subtitle tag & Edition!
            q.CommandText = "SELECT COUNT(*) FROM MovieTags mt JOIN Tags t ON t.Id=mt.TagId WHERE mt.MovieId=2 AND t.Name='字幕'";
            Assert.Equal(1L, Convert.ToInt64(await q.ExecuteScalarAsync()));
        }

        // Bug 2: MovieMetadataEditorService creating a new custom tag MUST assign a non-system category (IsSystem=0),
        //        and ReconcileLegacyMosaicCategoriesAsync MUST rescue previously misplaced tags out of system '评分'.
        var nfoSvc = new NfoService(dbPath, new MediaStoragePathResolver(dbPath, tempDir, Path.Combine(tempDir, "storage")));
        var editor = new MovieMetadataEditorService(dbPath, nfoSvc, new MovieNumberExtractor(FindRulesPath()));
        await editor.SaveAsync(1, new MovieMetadataEditorSaveCommand(
            Code: "TAG-001", Title: "测试生肉片", OriginalTitle: null, ReleaseDate: null, RuntimeMinutes: 0,
            ProviderRating: null, UserRating: null, ClearUserRating: false, Studio: null, Director: null,
            Series: null, Publisher: null, Description: null, Actors: [], Genres: [],
            Tags: ["全新自建标签", "无码"], LockedFields: [], WriteNfo: false, NfoPolicy: "none"));

        await FilenameSuffixTagService.ReconcileLegacyMosaicCategoriesAsync(dbPath);
        await using (var q = conn.CreateCommand()) {
            q.CommandText = "SELECT COALESCE(c.IsSystem, 0) FROM Tags t LEFT JOIN TagCategories c ON c.Id=t.CategoryId WHERE t.Name='全新自建标签'";
            Assert.Equal(0L, Convert.ToInt64(await q.ExecuteScalarAsync()));
            q.CommandText = "SELECT COALESCE(c.IsSystem, 0) FROM Tags t LEFT JOIN TagCategories c ON c.Id=t.CategoryId WHERE t.Id=901";
            Assert.Equal(0L, Convert.ToInt64(await q.ExecuteScalarAsync()));
            // Bug 3 (editor path): adding '无码' immediately updated MediaFiles.Edition!
            q.CommandText = "SELECT Edition FROM MediaFiles WHERE Id=11";
            Assert.Equal("无码", Convert.ToString(await q.ExecuteScalarAsync()));
        }

        // Bug 3 (ProductWriter path): removing '无码' via UpdateMovieTagsAsync immediately clears MediaFiles.Edition!
        long uncTagId;
        await using (var idCmd = conn.CreateCommand()) {
            idCmd.CommandText = "SELECT Id FROM Tags WHERE Name='无码' LIMIT 1";
            uncTagId = Convert.ToInt64(await idCmd.ExecuteScalarAsync());
        }
        await new ProductWriter(dbPath).UpdateMovieTagsAsync(1, new MovieTagsCommand(RemoveTagIds: [uncTagId]));
        await using (var q = conn.CreateCommand()) {
            q.CommandText = "SELECT COALESCE(Edition,'') FROM MediaFiles WHERE Id=11";
            Assert.Equal(string.Empty, Convert.ToString(await q.ExecuteScalarAsync()));
        }
    }

    [Fact]
    public async Task Issue60_ArchiveFolderSingleSource_SyncTiming_DisableFlatten_MultiActorFallback_AndNoTwoRoundMove()
    {
        await using SqliteConnection conn = await InitAndOpenAsync();
        string now = DateTimeOffset.UtcNow.ToString("O");
        string libRoot = Path.Combine(tempDir, "issue60-lib");
        string storageRoot = Path.Combine(tempDir, "issue60-storage");
        string subLooseDir = Path.Combine(libRoot, "待整理");
        Directory.CreateDirectory(libRoot);
        Directory.CreateDirectory(storageRoot);
        Directory.CreateDirectory(subLooseDir);

        string actVideo = Path.Combine(libRoot, "ACT-001.mp4");
        string flat1 = Path.Combine(subLooseDir, "FLAT-001.mp4");
        string flat2 = Path.Combine(subLooseDir, "FLAT-002.mp4");
        File.WriteAllBytes(actVideo, [1, 2, 3, 4]);
        File.WriteAllBytes(flat1, [1, 2, 3, 4]);
        File.WriteAllBytes(flat2, [5, 6, 7, 8]);

        await using (var cmd = conn.CreateCommand()) {
            cmd.CommandText = """
                INSERT INTO Libraries(Id, Name, LibraryType, StorageType, IsEnabled, AvailabilityStatus, CreatedAt, UpdatedAt)
                VALUES (1, '归档库', 'Standard', 'local', 1, 'Online', $now, $now);
                INSERT INTO LibraryFolders(LibraryId, FolderPath, NormalizedPath, IsEnabled, CreatedAt, UpdatedAt)
                VALUES (1, $libRoot, lower($libRoot), 1, $now, $now);

                INSERT INTO Movies(Id, Code, Title, IsScraped, ImportedAt, CreatedAt, UpdatedAt)
                VALUES
                  (301, 'ACT-001', '单演员新片', 0, $now, $now, $now),
                  (302, 'FLAT-001', '散片1', 1, $now, $now, $now),
                  (303, 'FLAT-002', '散片2', 1, $now, $now, $now);

                INSERT INTO MediaFiles(Id, MovieId, LibraryId, FilePath, NormalizedPath, FileName, Extension, FileSize, MediaType, SourceType, IsPrimary, ExistsState, CreatedAt, UpdatedAt)
                VALUES
                  (401, 301, 1, $actVideo, lower($actVideo), 'ACT-001.mp4', '.mp4', 4, 'Video', 'Local', 1, 'Present', $now, $now),
                  (402, 302, 1, $flat1, lower($flat1), 'FLAT-001.mp4', '.mp4', 4, 'Video', 'Local', 1, 'Present', $now, $now),
                  (403, 303, 1, $flat2, lower($flat2), 'FLAT-002.mp4', '.mp4', 4, 'Video', 'Local', 1, 'Present', $now, $now);

                INSERT INTO Actors(Id, Name, NormalizedName, CreatedAt, UpdatedAt)
                VALUES
                  (501, '三上悠亜', '三上悠亜', $now, $now),
                  (502, '明日花キララ', '明日花キララ', $now, $now);
                """;
            cmd.Parameters.AddWithValueSafe("$now", now);
            cmd.Parameters.AddWithValueSafe("$libRoot", libRoot);
            cmd.Parameters.AddWithValueSafe("$actVideo", actVideo);
            cmd.Parameters.AddWithValueSafe("$flat1", flat1);
            cmd.Parameters.AddWithValueSafe("$flat2", flat2);
            await cmd.ExecuteNonQueryAsync();
        }
        await using (var tx = (SqliteTransaction)await conn.BeginTransactionAsync()) {
            await LibraryStorageLayoutStore.SetOverrideAsync(conn, tx, 1, "per_movie_folder");
            await LibraryArchiveActorFolderStore.SetEnabledAsync(conn, tx, 1, true);
            await tx.CommitAsync();
        }

        var resolver = new MediaStoragePathResolver(dbPath, tempDir, storageRoot);
        var migrationSvc = new StorageLayoutMigrationService(dbPath, resolver, new TaskLogService(dbPath));

        // 1. Sync-time auto-archive with pendingActorNames (before MovieActors is written!) MUST place directly under <root>/<Actor>/<Code>/.
        AutoPerMovieFolderResult autoRes = await StorageLayoutMigrationService.TryEnsureDedicatedMovieFolderForSyncAsync(
            dbPath, resolver, 301, "ACT-001", CancellationToken.None, pendingActorNames: ["三上悠亜"]);
        Assert.True(autoRes.Moved);
        string expectedActorMovieDir = Path.Combine(libRoot, "三上悠亜", "ACT-001");
        Assert.Equal(expectedActorMovieDir, autoRes.TargetDirectory, ignoreCase: OperatingSystem.IsWindows());
        Assert.True(File.Exists(Path.Combine(expectedActorMovieDir, "ACT-001.mp4")));

        // Link actor 501 in DB (as ApplyLocalMetadataAsync does right after auto-folder).
        await using (var link = conn.CreateCommand()) {
            link.CommandText = "INSERT INTO MovieActors(MovieId, ActorId, SortOrder) VALUES (301, 501, 0)";
            await link.ExecuteNonQueryAsync();
        }

        // 2. Single-actor movie turning multi-actor while actor-folder is still ON MUST plan return to <root>/ACT-001/.
        await using (var addSecond = conn.CreateCommand()) {
            addSecond.CommandText = "INSERT INTO MovieActors(MovieId, ActorId, SortOrder) VALUES (301, 502, 1)";
            await addSecond.ExecuteNonQueryAsync();
        }
        StorageLayoutMigrationPreviewDto multiPreview = await migrationSvc.PreviewAsync(new(1, "per_movie_folder", IncludeVideos: true));
        Assert.True(multiPreview.ArchiveActorFolderEnabled);
        StorageLayoutMigrationItemPreviewDto multiActItem = Assert.Single(multiPreview.Items, i => i.MovieId == 301);
        Assert.Equal("Migrate", multiActItem.Action);
        Assert.Contains(multiActItem.SampleMoves, s => s.Contains("ACT-001/ACT-001.mp4") && !s.Contains("三上悠亜"));

        // Restore single actor and now test Issue #60: turning OFF ArchiveActorFolderEnabled MUST detect & flatten back to <root>/ACT-001/ and prune empty <root>/三上悠亜/.
        await using (var delSecond = conn.CreateCommand()) {
            delSecond.CommandText = "DELETE FROM MovieActors WHERE MovieId=301 AND ActorId=502";
            await delSecond.ExecuteNonQueryAsync();
        }
        await using (var tx = (SqliteTransaction)await conn.BeginTransactionAsync()) {
            await LibraryArchiveActorFolderStore.SetEnabledAsync(conn, tx, 1, false);
            await tx.CommitAsync();
        }

        StorageLayoutMigrationPreviewDto disablePreview = await migrationSvc.PreviewAsync(new(1, "per_movie_folder", IncludeVideos: true));
        Assert.False(disablePreview.ArchiveActorFolderEnabled);
        Assert.Equal(3, disablePreview.ActionableMovies);
        StorageLayoutMigrationLaunchResult launch = await migrationSvc.ExecuteConfirmedAsync(new(1, "per_movie_folder", true, disablePreview.ConfirmationToken));
        await migrationSvc.ExecuteTaskAsync(launch.TaskId, CancellationToken.None);

        // ACT-001 flattened to <root>/ACT-001/, old <root>/三上悠亜/ pruned!
        Assert.True(File.Exists(Path.Combine(libRoot, "ACT-001", "ACT-001.mp4")));
        Assert.False(Directory.Exists(Path.Combine(libRoot, "三上悠亜")));
        // Loose files in <root>/待整理/ moved directly to <root>/FLAT-001/ & <root>/FLAT-002/ in ONE step (zero two-round move!)
        Assert.True(File.Exists(Path.Combine(libRoot, "FLAT-001", "FLAT-001.mp4")));
        Assert.True(File.Exists(Path.Combine(libRoot, "FLAT-002", "FLAT-002.mp4")));
        Assert.False(Directory.Exists(subLooseDir));

        // Second preview MUST report 0 actionable (idempotent!).
        StorageLayoutMigrationPreviewDto secondPreview = await migrationSvc.PreviewAsync(new(1, "per_movie_folder", IncludeVideos: true));
        Assert.Equal(0, secondPreview.ActionableMovies);
        Assert.Equal(3, secondPreview.AlreadyCompliantMovies);
    }

    [Fact]
    public async Task NfoTagOnlyFallback_ManualImportAlignsWithSidecarImport()
    {
        await using SqliteConnection conn = await InitAndOpenAsync();
        string now = DateTimeOffset.UtcNow.ToString("O");
        string libRoot = Path.Combine(tempDir, "nfo-align");
        Directory.CreateDirectory(libRoot);
        string videoPath = Path.Combine(libRoot, "NFO-101.mp4");
        string nfoPath = Path.Combine(libRoot, "NFO-101.nfo");
        File.WriteAllBytes(videoPath, [1, 2, 3]);
        File.WriteAllText(nfoPath, """
            <?xml version="1.0" encoding="utf-8"?>
            <movie>
              <id>NFO-101</id>
              <title>MDCX 仅Tag测试</title>
              <tag>单体作品</tag>
              <tag>人妻</tag>
            </movie>
            """);

        await using (var cmd = conn.CreateCommand()) {
            cmd.CommandText = """
                INSERT INTO Libraries(Id, Name, LibraryType, StorageType, IsEnabled, AvailabilityStatus, CreatedAt, UpdatedAt)
                VALUES (1, '标准库', 'Standard', 'local', 1, 'Online', $now, $now);
                INSERT INTO Movies(Id, Code, Title, NfoPath, ImportedAt, CreatedAt, UpdatedAt)
                VALUES (1, 'NFO-101', 'NFO-101', $nfoPath, $now, $now, $now);
                INSERT INTO MediaFiles(Id, MovieId, LibraryId, FilePath, NormalizedPath, FileName, Extension, FileSize, MediaType, SourceType, IsPrimary, ExistsState, CreatedAt, UpdatedAt)
                VALUES (1, 1, 1, $videoPath, lower($videoPath), 'NFO-101.mp4', '.mp4', 3, 'Video', 'Local', 1, 'Present', $now, $now);
                """;
            cmd.Parameters.AddWithValueSafe("$now", now);
            cmd.Parameters.AddWithValueSafe("$nfoPath", nfoPath);
            cmd.Parameters.AddWithValueSafe("$videoPath", videoPath);
            await cmd.ExecuteNonQueryAsync();
        }

        var nfoService = new NfoService(dbPath, new MediaStoragePathResolver(dbPath, tempDir, Path.Combine(tempDir, "storage")));
        NfoPreview preview = await nfoService.PreviewImportAsync(1);
        await nfoService.ImportAsync(1, preview.ConfirmationToken);

        await using var check = conn.CreateCommand();
        check.CommandText = "SELECT COUNT(*) FROM MovieGenres mg JOIN Genres g ON g.Id=mg.GenreId WHERE mg.MovieId=1 AND g.Name IN ('单体作品','人妻')";
        Assert.Equal(2L, Convert.ToInt64(await check.ExecuteScalarAsync()));
        check.CommandText = "SELECT COUNT(*) FROM MovieTags WHERE MovieId=1";
        Assert.Equal(0L, Convert.ToInt64(await check.ExecuteScalarAsync()));
    }

    [Fact]
    public async Task RuleAuditFixes_DedupKeepPriority_FilePresentAndSubtitleBeatRenamedByLmm()
    {
        await using SqliteConnection conn = await InitAndOpenAsync();
        string now = DateTimeOffset.UtcNow.ToString("O");
        string real4kSub = Path.Combine(tempDir, "KEEP-001-C.mp4");
        File.WriteAllBytes(real4kSub, new byte[4096]);
        string missingOldRenamed = Path.Combine(tempDir, "KEEP-001-old-missing.mp4");
        string multiSub = Path.Combine(tempDir, "MULTI-002-C.mp4");
        string multiRaw = Path.Combine(tempDir, "MULTI-002-raw.mp4");
        File.WriteAllBytes(multiSub, new byte[1600]);
        File.WriteAllBytes(multiRaw, new byte[1800]);

        await using (var cmd = conn.CreateCommand()) {
            cmd.CommandText = """
                INSERT INTO Libraries(Id, Name, LibraryType, StorageType, IsEnabled, AvailabilityStatus, CreatedAt, UpdatedAt)
                VALUES (1, '标准库', 'Standard', 'local', 1, 'Online', $now, $now);
                INSERT INTO Movies(Id, Code, Title, DurationSeconds, IsScraped, CreatedAt, UpdatedAt)
                VALUES (1, 'KEEP-001', 'Missing Renamed', 7200, 1, $now, $now),
                       (2, 'KEEP-001', 'Present 4K Sub', 7200, 1, $now, $now),
                       (3, 'MULTI-002', 'Multi File Sub vs Raw', 7200, 1, $now, $now);
                INSERT INTO MediaFiles(Id, MovieId, LibraryId, FilePath, NormalizedPath, FileName, Extension, FileSize, ResolutionWidth, ResolutionHeight, DurationSeconds, MediaType, SourceType, IsPrimary, RenamedByLmm, ExistsState, Edition, CreatedAt, UpdatedAt)
                VALUES (1, 1, 1, $miss, lower($miss), 'KEEP-001-old-missing.mp4', '.mp4', 8000, 1920, 1080, 7200, 'Video', 'Local', 1, 1, 'Present', '', $now, $now),
                       (2, 2, 1, $real, lower($real), 'KEEP-001-C.mp4', '.mp4', 4096, 3840, 2160, 7200, 'Video', 'Local', 1, 0, 'Present', '字幕', $now, $now),
                       (3, 3, 1, $mraw, lower($mraw), 'MULTI-002-raw.mp4', '.mp4', 1800, 1920, 1080, 7200, 'Video', 'Local', 1, 0, 'Present', '', $now, $now),
                       (4, 3, 1, $msub, lower($msub), 'MULTI-002-C.mp4', '.mp4', 1600, 1920, 1080, 7200, 'Video', 'Local', 0, 0, 'Present', '字幕', $now, $now);
                """;
            cmd.Parameters.AddWithValueSafe("$now", now);
            cmd.Parameters.AddWithValueSafe("$miss", missingOldRenamed);
            cmd.Parameters.AddWithValueSafe("$real", real4kSub);
            cmd.Parameters.AddWithValueSafe("$mraw", multiRaw);
            cmd.Parameters.AddWithValueSafe("$msub", multiSub);
            await cmd.ExecuteNonQueryAsync();
        }

        // 1) Rule dedup: existing 4K subtitled file MUST beat missing RenamedByLmm=1 file
        DuplicateResultsDto ruleRes = await ProductReader.ReadDuplicateResultsAsync(dbPath, "code", 50);
        DuplicateGroupDto codeGroup = Assert.Single(ruleRes.Groups);
        DuplicateMovieDto kept = Assert.Single(codeGroup.Items, i => i.MovieId == 2);
        Assert.Equal("建议保留", kept.Recommendation);
        Assert.Contains("文件当前可访问", kept.RecommendationReasons);
        Assert.Contains("含中文字幕", kept.RecommendationReasons);

        // 2) Multi-file dedup: subtitled 1080p (1.6KB) MUST beat raw 1080p (1.8KB)
        MultiFileDuplicateResultsDto multiRes = await ProductReader.ReadMultiFileDuplicatesAsync(dbPath, bucket: "all", keepStrategy: "quality");
        MultiFileDuplicateGroupDto multiGroup = Assert.Single(multiRes.Groups, g => g.MovieId == 3);
        Assert.Equal(4, multiGroup.RecommendedKeepFileId);

        // 3) Visual dedup: subtitled 1080p MUST beat unsubtitled 1080p of slightly larger size
        ulong h1 = 0x1111111111111111UL;
        ulong h2 = 0x2222222222222222UL;
        var rawVis = new VisualDuplicateService.DbMovieRow(10, 100, "VIS-001", "Raw", "VIS-001.mp4", @"C:\v\VIS-001.mp4", 2_000_000, 1920, 1080, 3600, "Local", "Local", null, 0, false, true);
        var subVis = new VisualDuplicateService.DbMovieRow(11, 101, "VIS-001", "Sub", "VIS-001-C.mp4", @"C:\v\VIS-001-C.mp4", 1_800_000, 1920, 1080, 3600, "Local", "Local", "字幕", 0, false, true);
        var fp1 = new DenseVideoFingerprint(10, 100, rawVis.FileSize, 1, 3600, 1, [new(120f, h1), new(240f, h2)]);
        var fp2 = new DenseVideoFingerprint(11, 101, subVis.FileSize, 1, 3600, 1, [new(120f, h1), new(240f, h2)]);
        VisualDuplicateGroupDto visGroup = Assert.Single(VisualDuplicateService.ClusterDenseGroups([new(rawVis, fp1), new(subVis, fp2)], maxDistance: 10, mode: "all"));
        Assert.Equal(11, visGroup.Items[0].MovieId);
        Assert.Contains("含中文字幕", visGroup.Items[0].RecommendationReasons);
    }

    [Fact]
    public async Task RuleAuditFixes_AutomationNightBackupFrequencyAndDesktopMissedGraceWindow()
    {
        await using SqliteConnection conn = await InitAndOpenAsync();
        var store = new AutomationPlanStore(dbPath);
        await store.EnsureBuiltInPlansAsync();
        AutomationPlan backupPlan = Assert.Single(await store.ReadPlansAsync(), p => p.PlanKey == AutomationSchedulerCore.DatabaseBackupPlanKey);
        AutomationSchedule backupSched = Assert.Single(backupPlan.Schedules);
        Assert.Equal("01:55", backupSched.RunAt);

        // User explicitly customizing backup time back to 10:00 MUST NOT be overwritten on subsequent EnsureBuiltInPlansAsync
        await store.SetScheduleAsync(backupSched.Id, new(true, "daily", null, "10:00", 127));
        await store.EnsureBuiltInPlansAsync();
        AutomationSchedule afterCustom = Assert.Single((await store.ReadPlanAsync(backupPlan.Id))!.Schedules);
        Assert.Equal("10:00", afterCustom.RunAt);

        // Frequency days=3 skips day 1 & day 2 after last completed backup, runs on day 3
        DateTimeOffset lastCompleted = new(2026, 12, 10, 1, 55, 0, TimeSpan.Zero);
        Assert.True(AutomationSchedulerCore.ShouldSkipBackupByFrequency(lastCompleted.AddDays(1), lastCompleted, "Completed", 3, TimeZoneInfo.Utc));
        Assert.True(AutomationSchedulerCore.ShouldSkipBackupByFrequency(lastCompleted.AddDays(2), lastCompleted, "Completed", 3, TimeZoneInfo.Utc));
        Assert.False(AutomationSchedulerCore.ShouldSkipBackupByFrequency(lastCompleted.AddDays(3), lastCompleted, "Completed", 3, TimeZoneInfo.Utc));
        Assert.False(AutomationSchedulerCore.ShouldSkipBackupByFrequency(lastCompleted.AddDays(1), lastCompleted, "Completed", 1, TimeZoneInfo.Utc));

        AutomationScheduleDefinition backupDef = AutomationSchedulerCore.FindBuiltInSchedule(AutomationSchedulerCore.DatabaseBackupPlanKey, "default")!;
        DateTimeOffset? next3 = AutomationSchedulerCore.GetNextBackupOccurrence(backupDef, lastCompleted.AddMinutes(5), lastCompleted, 3, TimeZoneInfo.Utc);
        Assert.Equal(new DateTimeOffset(2026, 12, 13, 1, 55, 0, TimeSpan.Zero), next3);

        // Desktop 2-hour missed grace window prevents startup avalanche when PC was off overnight
        AutomationScheduleDefinition scanDef = AutomationSchedulerCore.FindBuiltInSchedule(AutomationSchedulerCore.LibraryScanPlanKey, AutomationSchedulerCore.IncrementalScanScheduleKey)!;
        var planState = new AutomationPlanState(scanDef.PlanKey, scanDef.ScheduleKey, true, null, null);
        // 10 hours late -> skipped with MISSED_WINDOW when 2h grace is set, but still due when grace is null (NAS 7x24)
        DateTimeOffset morningNow = new(2026, 12, 10, 11, 30, 0, TimeSpan.Zero);
        AutomationTriggerDecision desktopLate = AutomationSchedulerCore.Evaluate(scanDef, planState, morningNow, TimeZoneInfo.Utc, TimeSpan.FromHours(2));
        Assert.False(desktopLate.ShouldTrigger);
        Assert.Equal("MISSED_WINDOW", desktopLate.Reason);
        AutomationTriggerDecision nasLate = AutomationSchedulerCore.Evaluate(scanDef, planState, morningNow, TimeZoneInfo.Utc, missedGraceWindow: null);
        Assert.True(nasLate.ShouldTrigger);
        // Within 1 hour -> still triggers on desktop
        DateTimeOffset timelyNow = new(2026, 12, 10, 2, 15, 0, TimeSpan.Zero);
        AutomationTriggerDecision desktopTimely = AutomationSchedulerCore.Evaluate(scanDef, planState, timelyNow, TimeZoneInfo.Utc, TimeSpan.FromHours(2));
        Assert.True(desktopTimely.ShouldTrigger);
    }

    [Fact]
    public async Task RuleAuditFixes_EmptyPersonalCategory8888RemovedWhilePopulatedKept()
    {
        await using SqliteConnection conn = await InitAndOpenAsync();
        // Migration 0029 seeds empty category '8888'; ReconcileLegacyMosaicCategoriesAsync removes it when empty
        await using (var q = conn.CreateCommand()) {
            q.CommandText = "SELECT COUNT(*) FROM TagCategories WHERE Name='8888'";
            Assert.Equal(1L, Convert.ToInt64(await q.ExecuteScalarAsync()));
        }
        await FilenameSuffixTagService.ReconcileLegacyMosaicCategoriesAsync(dbPath);
        await using (var q = conn.CreateCommand()) {
            q.CommandText = "SELECT COUNT(*) FROM TagCategories WHERE Name='8888'";
            Assert.Equal(0L, Convert.ToInt64(await q.ExecuteScalarAsync()));
        }

        // If user actually placed a tag inside '8888', it MUST be preserved untouched
        string now = DateTimeOffset.UtcNow.ToString("O");
        await using (var cmd = conn.CreateCommand()) {
            cmd.CommandText = """
                INSERT INTO TagCategories(Id, Name, NormalizedName, SortOrder, IsSystem, CreatedAt, UpdatedAt)
                VALUES (99, '8888', '8888', 99, 0, $now, $now);
                INSERT INTO Tags(Name, NormalizedName, Source, CategoryId, CreatedAt, UpdatedAt)
                VALUES ('用户自留标签', '用户自留标签', 'User', 99, $now, $now);
                """;
            cmd.Parameters.AddWithValueSafe("$now", now);
            await cmd.ExecuteNonQueryAsync();
        }
        await FilenameSuffixTagService.ReconcileLegacyMosaicCategoriesAsync(dbPath);
        await using (var q = conn.CreateCommand()) {
            q.CommandText = "SELECT COUNT(*) FROM TagCategories WHERE Id=99 AND Name='8888'";
            Assert.Equal(1L, Convert.ToInt64(await q.ExecuteScalarAsync()));
        }
    }

    [Fact]
    public async Task RuleAuditFixes_SubtitleAutoSuppressRequiresThreeAttemptsAndIgnoresSevenDayCooldown()
    {
        await using SqliteConnection conn = await InitAndOpenAsync();
        string now = DateTimeOffset.UtcNow.ToString("O");
        await using (var cmd = conn.CreateCommand()) {
            cmd.CommandText = """
                INSERT INTO Movies(Id, Code, Title, CreatedAt, UpdatedAt) VALUES (701, 'SUB-701', 'New Release', $now, $now);
                INSERT INTO AppSettings(Key, ValueJson, ValueType, UpdatedAt)
                VALUES ('subtitles.noResultCooldown.v1', '{"701:zh-CN":1798000000}', 'json', $now)
                ON CONFLICT(Key) DO UPDATE SET ValueJson=excluded.ValueJson;
                """;
            cmd.Parameters.AddWithValueSafe("$now", now);
            await cmd.ExecuteNonQueryAsync();
        }

        // Single cooldown entry & 1~2 attempts MUST NOT permanently suppress
        Assert.DoesNotContain(701L, await MetadataHealthRules.ReadAutoSuppressedSubtitleMovieIdsAsync(conn));
        await MetadataHealthRules.RecordNoResultAttemptAsync(dbPath, 701, "subtitle");
        Assert.DoesNotContain(701L, await MetadataHealthRules.ReadAutoSuppressedSubtitleMovieIdsAsync(conn));
        await MetadataHealthRules.RecordNoResultAttemptAsync(dbPath, 701, "subtitle");
        Assert.DoesNotContain(701L, await MetadataHealthRules.ReadAutoSuppressedSubtitleMovieIdsAsync(conn));
        // 3rd no-result attempt across cooldown cycles triggers auto-suppression
        await MetadataHealthRules.RecordNoResultAttemptAsync(dbPath, 701, "subtitle");
        Assert.Contains(701L, await MetadataHealthRules.ReadAutoSuppressedSubtitleMovieIdsAsync(conn));
    }

    [Fact]
    public void RuleAuditFixes_AccessLockLockAllDevicesRevokesAllRememberedSessions()
    {
        var lockSvc = new AccessLockService(dbPath);
        var setupCtx = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        Assert.True(lockSvc.Configure(new("pass1234", "pass1234", "宠物名？", "旺财"), setupCtx).Success);

        var phoneCtx = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        AccessLockResultDto phoneUnlock = lockSvc.Unlock(new("pass1234", Remember: true), phoneCtx);
        Assert.True(phoneUnlock.Success);
        Assert.False(string.IsNullOrWhiteSpace(phoneUnlock.AccessToken));

        var desktopCtx = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        AccessLockResultDto desktopUnlock = lockSvc.Unlock(new("pass1234", Remember: true), desktopCtx);
        Assert.True(desktopUnlock.Success);

        var phoneAuthCtx = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        phoneAuthCtx.Request.Headers["X-LMM-Access-Token"] = phoneUnlock.AccessToken;
        var desktopAuthCtx = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        desktopAuthCtx.Request.Headers["X-LMM-Access-Token"] = desktopUnlock.AccessToken;
        Assert.True(lockSvc.IsUnlocked(phoneAuthCtx));
        Assert.True(lockSvc.IsUnlocked(desktopAuthCtx));

        // Locking current desktop ONLY leaves phone remembered session unlocked
        lockSvc.Lock(desktopAuthCtx);
        Assert.False(lockSvc.IsUnlocked(desktopAuthCtx));
        Assert.True(lockSvc.IsUnlocked(phoneAuthCtx));

        // LockAllDevices revokes EVERY remembered session across all devices
        AccessLockResultDto lockAllRes = lockSvc.LockAllDevices(phoneAuthCtx);
        Assert.True(lockAllRes.Success);
        Assert.True(lockAllRes.Locked);
        Assert.False(lockSvc.IsUnlocked(phoneAuthCtx));
        Assert.False(lockSvc.IsUnlocked(desktopAuthCtx));
    }

    [Fact]
    public async Task V375V11_UpgradeReconciliation_HealsManagedAndCodeSidecarSubtitlesAndCleansLegacyCensored()
    {
        string libDir = Path.Combine(tempDir, "lib-v11");
        string folderPerMovie = Path.Combine(libDir, "SSIS-102");
        string customStorage = Path.Combine(tempDir, "custom-storage-v11");
        Directory.CreateDirectory(folderPerMovie);
        Directory.CreateDirectory(Path.Combine(customStorage, "SSIS-101"));

        string vid1 = Path.Combine(libDir, "SSIS-101.mp4");
        string vid2 = Path.Combine(folderPerMovie, "SSIS-102-1080p.mp4");
        string vid3 = Path.Combine(libDir, "INDIE-103.mp4");
        string vid4 = Path.Combine(libDir, "SSIS-104-有码.mp4");
        await File.WriteAllTextAsync(vid1, "v1");
        await File.WriteAllTextAsync(vid2, "v2");
        await File.WriteAllTextAsync(vid3, "v3");
        await File.WriteAllTextAsync(vid4, "v4");
        // Managed subtitle in custom storage for SSIS-101; code-matched sidecar in per-movie folder for SSIS-102
        await File.WriteAllTextAsync(Path.Combine(customStorage, "SSIS-101", "SSIS-101.zh-CN.srt"), "1\n00:00:01,000 --> 00:00:03,000\n中文字幕\n");
        await File.WriteAllTextAsync(Path.Combine(folderPerMovie, "SSIS-102.zh-CN.srt"), "1\n00:00:01,000 --> 00:00:03,000\n外挂字幕\n");

        string now = DateTimeOffset.UtcNow.ToString("O");
        await using (var conn = await InitAndOpenAsync()) {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                INSERT INTO Libraries(Id, Name, LibraryType, IsEnabled, AvailabilityStatus, CreatedAt, UpdatedAt)
                VALUES (1, '主库', 'Standard', 1, 'Online', '{now}', '{now}');
                INSERT INTO LibraryFolders(LibraryId, FolderPath, NormalizedPath, IsEnabled, CreatedAt, UpdatedAt)
                VALUES (1, $libDir, $libDir, 1, '{now}', '{now}');
                INSERT INTO Movies(Id, Code, Title, IsScraped, ImportedAt, CreatedAt, UpdatedAt)
                VALUES (101, 'SSIS-101', 'Managed Sub Movie', 1, '{now}', '{now}', '{now}'),
                       (102, 'SSIS-102', 'Code Sidecar Movie', 1, '{now}', '{now}', '{now}'),
                       (103, 'INDIE-103', 'Bare Legacy Censored', 1, '{now}', '{now}', '{now}'),
                       (104, 'SSIS-104', 'Explicit Censored', 1, '{now}', '{now}', '{now}');
                INSERT INTO MediaFiles(Id, LibraryId, MovieId, FilePath, NormalizedPath, FileName, MediaType, ExistsState, IsPrimary, Edition, CreatedAt, UpdatedAt)
                VALUES (1, 1, 101, $v1, $v1, 'SSIS-101.mp4', 'Video', 'Present', 1, NULL, '{now}', '{now}'),
                       (2, 1, 102, $v2, $v2, 'SSIS-102-1080p.mp4', 'Video', 'Present', 1, NULL, '{now}', '{now}'),
                       (3, 1, 103, $v3, $v3, 'INDIE-103.mp4', 'Video', 'Present', 1, '有码', '{now}', '{now}'),
                       (4, 1, 104, $v4, $v4, 'SSIS-104-有码.mp4', 'Video', 'Present', 1, '有码', '{now}', '{now}');
                INSERT INTO Tags(Id, Name, NormalizedName, Source, CreatedAt, UpdatedAt)
                VALUES (11, '字幕', '字幕', 'User', '{now}', '{now}'),
                       (12, '有码', '有码', 'User', '{now}', '{now}');
                -- Simulate V10 mis-clean: SSIS-101 & SSIS-102 lost '字幕', while SSIS-103 & SSIS-104 still carry historical '有码'
                INSERT INTO MovieTags(MovieId, TagId, CreatedAt)
                VALUES (103, 12, '{now}'), (104, 12, '{now}');
                INSERT INTO AppSettings(Key, ValueJson, ValueType, UpdatedAt)
                VALUES ('mediaStorage.rootPath', $rootJson, 'string', '{now}'),
                       ('{FilenameSuffixTagService.Issue59CleanupDoneKey}', 'true', 'boolean', '{now}')
                ON CONFLICT(Key) DO UPDATE SET ValueJson=excluded.ValueJson;
                """;
            cmd.Parameters.AddWithValue("$libDir", libDir);
            cmd.Parameters.AddWithValue("$v1", vid1);
            cmd.Parameters.AddWithValue("$v2", vid2);
            cmd.Parameters.AddWithValue("$v3", vid3);
            cmd.Parameters.AddWithValue("$v4", vid4);
            cmd.Parameters.AddWithValue("$rootJson", System.Text.Json.JsonSerializer.Serialize(customStorage));
            await cmd.ExecuteNonQueryAsync();
        }

        UpgradeTagReconciliationResult res = await FilenameSuffixTagService.RunOneTimeUpgradeTagReconciliationAsync(dbPath);
        Assert.Equal(2, res.RestoredSubtitles);
        Assert.Equal(1, res.CleanedLegacyCensored);

        await using var verify = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        await verify.OpenAsync();
        async Task<long> HasTag(long mid, long tid) {
            await using var c = verify.CreateCommand();
            c.CommandText = "SELECT COUNT(*) FROM MovieTags WHERE MovieId=$m AND TagId=$t";
            c.Parameters.AddWithValue("$m", mid);
            c.Parameters.AddWithValue("$t", tid);
            return Convert.ToInt64(await c.ExecuteScalarAsync());
        }
        Assert.Equal(1, await HasTag(101, 11)); // Managed subtitle restored
        Assert.Equal(1, await HasTag(102, 11)); // Code-matched sidecar subtitle restored
        Assert.Equal(0, await HasTag(103, 12)); // Legacy default 有码 cleaned
        Assert.Equal(1, await HasTag(104, 12)); // Explicit 有码 preserved

        // Idempotent on second startup
        UpgradeTagReconciliationResult second = await FilenameSuffixTagService.RunOneTimeUpgradeTagReconciliationAsync(dbPath);
        Assert.Equal(0, second.RestoredSubtitles);
        Assert.Equal(0, second.CleanedLegacyCensored);
    }

    [Fact]
    public async Task V375V11_SubtitleUploadDeleteAndFilenameHardcoded_FullLifecycleClosure()
    {
        string libDir = Path.Combine(tempDir, "lib-sub-lifecycle");
        string storageRoot = Path.Combine(tempDir, "storage-sub-lifecycle");
        Directory.CreateDirectory(libDir);
        Directory.CreateDirectory(storageRoot);
        string v1 = Path.Combine(libDir, "SSIS-201.mp4");
        string v2C = Path.Combine(libDir, "SSIS-202-C.mp4");
        string v2Raw = Path.Combine(libDir, "SSIS-202.mp4");
        await File.WriteAllTextAsync(v1, "v1");
        await File.WriteAllTextAsync(v2C, "v2c");
        await File.WriteAllTextAsync(v2Raw, "v2r");

        string now = DateTimeOffset.UtcNow.ToString("O");
        await using (var conn = await InitAndOpenAsync()) {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                INSERT INTO Libraries(Id, Name, LibraryType, StorageType, IsEnabled, AvailabilityStatus, CreatedAt, UpdatedAt)
                VALUES (1, '本地库', 'Standard', 'local', 1, 'Online', '{now}', '{now}'),
                       (2, '云盘库', 'Standard', 'remote_cloud', 1, 'Online', '{now}', '{now}');
                INSERT INTO Movies(Id, Code, Title, IsScraped, ImportedAt, CreatedAt, UpdatedAt)
                VALUES (201, 'SSIS-201', 'Upload Delete Test', 1, '{now}', '{now}', '{now}'),
                       (202, 'SSIS-202', 'MultiFile Hardcoded Test', 1, '{now}', '{now}', '{now}'),
                       (203, 'SSIS-203', 'Cloud Sub Movie', 1, '{now}', '{now}', '{now}');
                INSERT INTO MediaFiles(Id, LibraryId, MovieId, FilePath, NormalizedPath, FileName, MediaType, ExistsState, IsPrimary, CreatedAt, UpdatedAt)
                VALUES (1, 1, 201, $v1, $v1, 'SSIS-201.mp4', 'Video', 'Present', 1, '{now}', '{now}'),
                       (2, 1, 202, $v2c, $v2c, 'SSIS-202-C.mp4', 'Video', 'Present', 1, '{now}', '{now}'),
                       (3, 1, 202, $v2r, $v2r, 'SSIS-202.mp4', 'Video', 'Present', 0, '{now}', '{now}'),
                       (4, 2, 203, 'cloud://lib2/SSIS-203.mp4', 'cloud://lib2/ssis-203.mp4', 'SSIS-203.mp4', 'Video', 'Present', 1, '{now}', '{now}');
                INSERT INTO CloudSubtitleFiles(MovieId, MediaFileId, LibraryId, RelativePath, FileName, Format, CreatedAt, UpdatedAt)
                VALUES (203, 4, 2, '/SSIS-203.srt', 'SSIS-203.srt', 'srt', '{now}', '{now}');
                INSERT INTO Tags(Id, Name, NormalizedName, Source, CreatedAt, UpdatedAt)
                VALUES (11, '字幕', '字幕', 'User', '{now}', '{now}');
                -- Prior manual exclusion on '字幕' must be cleared when user explicitly uploads/downloads a real subtitle
                INSERT INTO MovieTagExclusions(MovieId, TagId, CreatedAt) VALUES (201, 11, '{now}');
                INSERT INTO AppSettings(Key, ValueJson, ValueType, UpdatedAt)
                VALUES ('mediaStorage.rootPath', $rootJson, 'string', '{now}')
                ON CONFLICT(Key) DO UPDATE SET ValueJson=excluded.ValueJson;
                """;
            cmd.Parameters.AddWithValue("$v1", v1);
            cmd.Parameters.AddWithValue("$v2c", v2C);
            cmd.Parameters.AddWithValue("$v2r", v2Raw);
            cmd.Parameters.AddWithValue("$rootJson", System.Text.Json.JsonSerializer.Serialize(storageRoot));
            await cmd.ExecuteNonQueryAsync();
        }

        var resolver = new MediaStoragePathResolver(dbPath, AppContext.BaseDirectory);
        var subSvc = new VideoSubtitleService(dbPath, new FfmpegLocator(dbPath, tempDir, searchEnvironmentPath: false),
            new FfmpegPluginSettingsService(dbPath), new ResourceAccessTicketService(), resolver);

        // 1. Upload managed subtitle clears exclusion, adds '字幕' tag, sets Edition
        byte[] srtBytes = System.Text.Encoding.UTF8.GetBytes("1\n00:00:01,000 --> 00:00:03,000\n测试字幕\n");
        await using (var ms = new MemoryStream(srtBytes)) {
            VideoSubtitleListDto afterUpload = await subSvc.UploadManagedSubtitleAsync(201, 1, "SSIS-201.zh-CN.srt", ms, srtBytes.Length, CancellationToken.None);
            Assert.Single(afterUpload.Items);
            Assert.False(afterUpload.IsFilenameHardcoded);
        }
        await using (var verify = new SqliteConnection($"Data Source={dbPath};Pooling=False")) {
            await verify.OpenAsync();
            await using var c = verify.CreateCommand();
            c.CommandText = "SELECT COUNT(*) FROM MovieTags WHERE MovieId=201 AND TagId=11";
            Assert.Equal(1L, Convert.ToInt64(await c.ExecuteScalarAsync()));
            c.CommandText = "SELECT COUNT(*) FROM MovieTagExclusions WHERE MovieId=201 AND TagId=11";
            Assert.Equal(0L, Convert.ToInt64(await c.ExecuteScalarAsync()));
        }

        // 2. Deleting the only managed subtitle removes auto-attached '字幕' tag when no other evidence remains
        VideoSubtitleListDto afterDelete = await subSvc.DeleteManagedSubtitleAsync(201, 1, "SSIS-201.zh-CN.srt", CancellationToken.None);
        Assert.Empty(afterDelete.Items);
        await using (var verify = new SqliteConnection($"Data Source={dbPath};Pooling=False")) {
            await verify.OpenAsync();
            await using var c = verify.CreateCommand();
            c.CommandText = "SELECT COUNT(*) FROM MovieTags WHERE MovieId=201 AND TagId=11";
            Assert.Equal(0L, Convert.ToInt64(await c.ExecuteScalarAsync()));
        }

        // 3. Multi-file IsFilenameHardcoded is strictly per selected file
        VideoSubtitleListDto fileCState = await subSvc.ListAsync(202, 2, CancellationToken.None);
        VideoSubtitleListDto fileRawState = await subSvc.ListAsync(202, 3, CancellationToken.None);
        Assert.True(fileCState.IsFilenameHardcoded);
        Assert.False(fileRawState.IsFilenameHardcoded);

        // 4. CloudSubtitleFiles prevents missing-subtitle report & lights up card badge
        await using (var optConn = new SqliteConnection($"Data Source={dbPath};Pooling=False")) {
            await optConn.OpenAsync();
            await MetadataHealthRules.WriteEnabledFieldsAsync(optConn, null, MetadataHealthRules.DefaultEnabledFields.Append("subtitle").ToArray());
        }
        var subCat = new SubtitleCatSyncService(dbPath, subSvc, new MetadataProviderSettingsService(dbPath), new TaskLogService(dbPath));
        MissingSubtitlesReportDto report = await subCat.ReadMissingSubtitlesReportAsync(CancellationToken.None, forceRefresh: true);
        Assert.DoesNotContain(report.Items, item => item.MovieId == 203);
        Assert.Contains(report.Items, item => item.MovieId == 201);

        IReadOnlyList<MediaCardDto> cards = await ProductReader.ReadCardsByIdsAsync(dbPath, "http://127.0.0.1:47831", [201, 202, 203]);
        MediaCardDto? cloudCard = cards.FirstOrDefault(x => x.DataId == 203);
        Assert.NotNull(cloudCard);
        Assert.True(cloudCard!.HasChineseSubtitle);
    }

    [Fact]
    public async Task V375V11_ActorLifecycleClosure_RenameAlias_BlockedMale_CinemaIsolation_PruneExternalIds()
    {
        string now = DateTimeOffset.UtcNow.ToString("O");
        await using (var conn = await InitAndOpenAsync()) {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                INSERT INTO Libraries(Id, Name, LibraryType, IsEnabled, IsTmdbMovie, IsPublicSpace, CreatedAt, UpdatedAt)
                VALUES (1, '私密库', 'Standard', 1, 0, 0, '{now}', '{now}'),
                       (2, '隐藏院线库', 'Standard', 1, 1, 0, '{now}', '{now}');
                INSERT INTO Movies(Id, Code, Title, ImportedAt, CreatedAt, UpdatedAt)
                VALUES (301, 'SSIS-301', 'Private Movie', '{now}', '{now}', '{now}'),
                       (302, '', 'Hidden Cinema Uncoded Movie', '{now}', '{now}', '{now}');
                INSERT INTO MediaFiles(Id, LibraryId, MovieId, FilePath, NormalizedPath, FileName, MediaType, ExistsState, IsPrimary, CreatedAt, UpdatedAt)
                VALUES (1, 1, 301, '/media/SSIS-301.mp4', '/media/ssis-301.mp4', 'SSIS-301.mp4', 'Video', 'Present', 1, '{now}', '{now}'),
                       (2, 2, 302, '/cinema/Inception 2010.mp4', '/cinema/inception 2010.mp4', 'Inception 2010.mp4', 'Video', 'Present', 1, '{now}', '{now}');
                INSERT INTO Actors(Id, Name, NormalizedName, Alias, Gender, Source, CreatedAt, UpdatedAt)
                VALUES (10, '三上悠亜', '三上悠亜', NULL, 2, 'Scraper', '{now}', '{now}'),
                       (11, '冷门男优甲', '冷门男优甲', NULL, 1, 'Scraper', '{now}', '{now}'),
                       (12, '莱昂纳多', '莱昂纳多', NULL, 1, 'Scraper', '{now}', '{now}'),
                       (13, '待修剪零片演员', '待修剪零片演员', NULL, 2, 'Scraper', '{now}', '{now}');
                INSERT INTO MovieActors(MovieId, ActorId, RoleName, SortOrder)
                VALUES (301, 10, '', 0), (301, 11, '', 1), (302, 12, '', 0);
                INSERT INTO ExternalIds(EntityType, EntityId, Provider, ExternalId)
                VALUES ('Actor', 13, 'MetaTube', 'ext-actor-13');
                """;
            await cmd.ExecuteNonQueryAsync();
        }

        // 1. Renaming actor preserves non-dirty old name in Alias
        var writer = new ProductWriter(dbPath);
        await writer.UpdateActorAsync(10, new ActorCommand("三上悠亚", null, null, null, null));
        await using (var check = new SqliteConnection($"Data Source={dbPath};Pooling=False")) {
            await check.OpenAsync();
            await using var c = check.CreateCommand();
            c.CommandText = "SELECT Alias FROM Actors WHERE Id=10";
            string alias = Convert.ToString(await c.ExecuteScalarAsync()) ?? "";
            Assert.Contains("三上悠亜", alias);
        }

        // 2. Cinema library (IsTmdbMovie=1, IsPublicSpace=0) actor is excluded from male/empty actor cleanup
        var catalog = new ActorCatalogService(dbPath);
        EmptyActorCleanPreviewDto preview = await catalog.PreviewEmptyActorsCleanAsync(includeMaleActors: true);
        Assert.Contains(preview.Items, a => a.Id == 11);
        Assert.DoesNotContain(preview.Items, a => a.Id == 12);

        // 3. Cleaning male actor adds it to ActorGovernanceStore blocklist; manual creation unblocks it
        EmptyActorCleanResultDto cleanRes = await catalog.CleanEmptyActorsAsync(new EmptyActorCleanCommand(
            ConfirmationToken: preview.ConfirmationToken,
            ActorIds: [11],
            IncludeMaleActors: true));
        Assert.Equal(1, cleanRes.DeletedCount);
        await using (var check = new SqliteConnection($"Data Source={dbPath};Pooling=False")) {
            await check.OpenAsync();
            HashSet<string> blocked = await ActorGovernanceStore.ReadBlockedNamesAsync(check);
            Assert.Contains(ActorGovernanceStore.NormalizeKey("冷门男优甲"), blocked);
        }

        await catalog.CreateCustomActorAsync(new CustomActorCreateCommand(Name: "冷门男优甲", CategoryId: null));
        await using (var check = new SqliteConnection($"Data Source={dbPath};Pooling=False")) {
            await check.OpenAsync();
            HashSet<string> blockedAfterCreate = await ActorGovernanceStore.ReadBlockedNamesAsync(check);
            Assert.DoesNotContain(ActorGovernanceStore.NormalizeKey("冷门男优甲"), blockedAfterCreate);
        }

        // 4. CleanupOrphanedSystemActorsInTransactionAsync cleans orphan ExternalIds(EntityType='Actor')
        await using (var conn = new SqliteConnection($"Data Source={dbPath};Pooling=False")) {
            await conn.OpenAsync();
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync();
            int pruned = await ActorCatalogService.CleanupOrphanedSystemActorsInTransactionAsync(conn, tx, [13]);
            await tx.CommitAsync();
            Assert.Equal(1, pruned);
            await using var c = conn.CreateCommand();
            c.CommandText = "SELECT COUNT(*) FROM ExternalIds WHERE EntityType='Actor' AND EntityId=13";
            Assert.Equal(0L, Convert.ToInt64(await c.ExecuteScalarAsync()));
        }

        // 5. Hex-hash folder/filename tokens ending in [0-9]c must NOT false-positive as subtitle suffix,
        // while real movie-code suffixes (SSIS-001C / SSIS-001-01C) still match.
        Assert.False(FilenameSuffixTagService.HasFileLevelSubtitleIndicator(
            @"C:\Temp\lmm-375-tests-a1b2c3d4e5f60789c\MULTI-002-raw.mp4",
            "lmm-375-tests-a1b2c3d4e5f60789c"));
        Assert.False(FilenameSuffixTagService.HasFileLevelSubtitleIndicator("SSIS-001 [f49c].mp4"));
        Assert.True(FilenameSuffixTagService.HasFileLevelSubtitleIndicator("SSIS-001C.mp4"));
        Assert.True(FilenameSuffixTagService.HasFileLevelSubtitleIndicator("SSIS-001-01C.mp4"));
    }

    [Fact]
    public async Task V375V12_CommercialCensoredInference_MutexUserOverrideAndAiTimeoutDiag()
    {
        // 1. Single-source high-confidence commercial censored classification checks
        Assert.True(FilenameSuffixTagService.IsHighConfidenceCommercialCensored("SSIS-123", null, null, isStandardLibrary: true, isScraped: false));
        Assert.True(FilenameSuffixTagService.IsHighConfidenceCommercialCensored("3DSVR-1024", null, null, isStandardLibrary: true, isScraped: false));
        Assert.True(FilenameSuffixTagService.IsHighConfidenceCommercialCensored("CUSTOM-001", ["MOODYZ"], null, isStandardLibrary: true, isScraped: true));
        Assert.True(FilenameSuffixTagService.IsHighConfidenceCommercialCensored("CUSTOM-002", null, ["FANZA"], isStandardLibrary: true, isScraped: true));
        Assert.False(FilenameSuffixTagService.IsHighConfidenceCommercialCensored("INDIE-999", ["SmallStudio"], ["MetaTube"], isStandardLibrary: true, isScraped: true));
        Assert.False(FilenameSuffixTagService.IsHighConfidenceCommercialCensored("FC2-PPV-1234567", ["S1 NO.1 STYLE"], ["FANZA"], isStandardLibrary: true, isScraped: true));
        Assert.False(FilenameSuffixTagService.IsHighConfidenceCommercialCensored("SSIS-123", ["S1 NO.1 STYLE"], ["FANZA"], isStandardLibrary: false, isScraped: true));

        // 2. Database end-to-end: V11->V12 upgrade reconciliation restores commercial 有码 while honoring
        //    filename 无码/AI-破解 mutex, manual 无码 tag, manual exclusion (MovieTagExclusions), and per-file multi-file isolation.
        string libDir = Path.Combine(tempDir, "lib-v12-std");
        Directory.CreateDirectory(libDir);
        string pStdCommercial = Path.Combine(libDir, "SSIS-501.mp4");
        string pStdStudio = Path.Combine(libDir, "ZLAB-502.mp4");
        string pStdIndie = Path.Combine(libDir, "INDIE-503.mp4");
        string pStdUncFile = Path.Combine(libDir, "SSIS-504-U.mp4");
        string pStdCrackedFile = Path.Combine(libDir, "SSIS-505-LTX.mp4");
        string pStdExcluded = Path.Combine(libDir, "SSIS-506.mp4");
        string pStdManualUnc = Path.Combine(libDir, "SSIS-507.mp4");
        string pMultiRaw = Path.Combine(libDir, "SSIS-508.mp4");
        string pMultiUnc = Path.Combine(libDir, "SSIS-508-U.mp4");
        string pLocalCommercial = Path.Combine(libDir, "SSIS-509.mp4");
        foreach (string p in new[] { pStdCommercial, pStdStudio, pStdIndie, pStdUncFile, pStdCrackedFile, pStdExcluded, pStdManualUnc, pMultiRaw, pMultiUnc, pLocalCommercial })
            await File.WriteAllTextAsync(p, "v");

        string now = DateTimeOffset.UtcNow.ToString("O");
        await using (var conn = await InitAndOpenAsync()) {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                INSERT INTO Libraries(Id, Name, LibraryType, IsEnabled, AvailabilityStatus, CreatedAt, UpdatedAt)
                VALUES (1, '标准库', 'Standard', 1, 'Online', '{now}', '{now}'),
                       (2, '普通库', 'Local', 1, 'Online', '{now}', '{now}');
                INSERT INTO Movies(Id, Code, Title, IsScraped, ImportedAt, CreatedAt, UpdatedAt)
                VALUES (501, 'SSIS-501', 'S1 Prefix', 1, '{now}', '{now}', '{now}'),
                       (502, 'ZLAB-502', 'Moodyz Studio', 1, '{now}', '{now}', '{now}'),
                       (503, 'INDIE-503', 'Unknown Indie', 1, '{now}', '{now}', '{now}'),
                       (504, 'SSIS-504', 'Leaked Uncensored', 1, '{now}', '{now}', '{now}'),
                       (505, 'SSIS-505', 'AI Cracked', 1, '{now}', '{now}', '{now}'),
                       (506, 'SSIS-506', 'User Excluded Censored', 1, '{now}', '{now}', '{now}'),
                       (507, 'SSIS-507', 'User Manual Uncensored', 1, '{now}', '{now}', '{now}'),
                       (508, 'SSIS-508', 'Multi File Cross Edition', 1, '{now}', '{now}', '{now}'),
                       (509, 'SSIS-509', 'Local Lib Never Inferred', 1, '{now}', '{now}', '{now}');
                INSERT INTO Studios(Id, Name, NormalizedName) VALUES (1, 'MOODYZ', 'moodyz');
                INSERT INTO MovieStudios(MovieId, StudioId, RelationType) VALUES (502, 1, 'Studio');
                INSERT INTO MediaFiles(Id, LibraryId, MovieId, FilePath, NormalizedPath, FileName, MediaType, ExistsState, IsPrimary, CreatedAt, UpdatedAt)
                VALUES (1, 1, 501, $p1, $p1, 'SSIS-501.mp4', 'Video', 'Present', 1, '{now}', '{now}'),
                       (2, 1, 502, $p2, $p2, 'ZLAB-502.mp4', 'Video', 'Present', 1, '{now}', '{now}'),
                       (3, 1, 503, $p3, $p3, 'INDIE-503.mp4', 'Video', 'Present', 1, '{now}', '{now}'),
                       (4, 1, 504, $p4, $p4, 'SSIS-504-U.mp4', 'Video', 'Present', 1, '{now}', '{now}'),
                       (5, 1, 505, $p5, $p5, 'SSIS-505-LTX.mp4', 'Video', 'Present', 1, '{now}', '{now}'),
                       (6, 1, 506, $p6, $p6, 'SSIS-506.mp4', 'Video', 'Present', 1, '{now}', '{now}'),
                       (7, 1, 507, $p7, $p7, 'SSIS-507.mp4', 'Video', 'Present', 1, '{now}', '{now}'),
                       (8, 1, 508, $p8a, $p8a, 'SSIS-508.mp4', 'Video', 'Present', 1, '{now}', '{now}'),
                       (9, 1, 508, $p8b, $p8b, 'SSIS-508-U.mp4', 'Video', 'Present', 0, '{now}', '{now}'),
                       (10, 2, 509, $p9, $p9, 'SSIS-509.mp4', 'Video', 'Present', 1, '{now}', '{now}');
                INSERT INTO Tags(Id, Name, NormalizedName, Source, CreatedAt, UpdatedAt)
                VALUES (12, '有码', '有码', 'User', '{now}', '{now}'),
                       (13, '无码', '无码', 'User', '{now}', '{now}');
                -- Simulate V11 already ran V375UpgradeReconcileDoneKey, user manually excluded 有码 on 506, and manually tagged 无码 on 507
                INSERT INTO MovieTagExclusions(MovieId, TagId, CreatedAt) VALUES (506, 12, '{now}');
                INSERT INTO MovieTags(MovieId, TagId, CreatedAt) VALUES (507, 13, '{now}');
                INSERT INTO AppSettings(Key, ValueJson, ValueType, UpdatedAt)
                VALUES ('{FilenameSuffixTagService.Issue59CleanupDoneKey}', 'true', 'boolean', '{now}'),
                       ('{FilenameSuffixTagService.V375UpgradeReconcileDoneKey}', 'true', 'boolean', '{now}')
                ON CONFLICT(Key) DO UPDATE SET ValueJson=excluded.ValueJson;
                """;
            cmd.Parameters.AddWithValue("$p1", pStdCommercial);
            cmd.Parameters.AddWithValue("$p2", pStdStudio);
            cmd.Parameters.AddWithValue("$p3", pStdIndie);
            cmd.Parameters.AddWithValue("$p4", pStdUncFile);
            cmd.Parameters.AddWithValue("$p5", pStdCrackedFile);
            cmd.Parameters.AddWithValue("$p6", pStdExcluded);
            cmd.Parameters.AddWithValue("$p7", pStdManualUnc);
            cmd.Parameters.AddWithValue("$p8a", pMultiRaw);
            cmd.Parameters.AddWithValue("$p8b", pMultiUnc);
            cmd.Parameters.AddWithValue("$p9", pLocalCommercial);
            await cmd.ExecuteNonQueryAsync();
        }

        // Run startup upgrade reconciliation (V11 -> V12) and manual backfill
        await FilenameSuffixTagService.RunOneTimeUpgradeTagReconciliationAsync(dbPath);
        await FilenameSuffixTagService.BackfillAllMoviesAsync(dbPath);

        await using (var check = new SqliteConnection($"Data Source={dbPath};Pooling=False")) {
            await check.OpenAsync();
            async Task<long> HasTag(long mid, long tid) {
                await using var c = check.CreateCommand();
                c.CommandText = "SELECT COUNT(*) FROM MovieTags WHERE MovieId=$m AND TagId=$t";
                c.Parameters.AddWithValue("$m", mid);
                c.Parameters.AddWithValue("$t", tid);
                return Convert.ToInt64(await c.ExecuteScalarAsync());
            }
            async Task<string?> FileEdition(long fid) {
                await using var c = check.CreateCommand();
                c.CommandText = "SELECT Edition FROM MediaFiles WHERE Id=$id";
                c.Parameters.AddWithValue("$id", fid);
                object? raw = await c.ExecuteScalarAsync();
                return raw is null or DBNull ? null : Convert.ToString(raw);
            }

            Assert.Equal(1, await HasTag(501, 12)); // S1 prefix -> 有码
            Assert.Equal(1, await HasTag(502, 12)); // MOODYZ studio -> 有码
            Assert.Equal(0, await HasTag(503, 12)); // Unknown indie -> stays untagged
            Assert.Equal(0, await HasTag(504, 12)); // Filename -U -> never double-tagged 有码
            Assert.Equal(0, await HasTag(505, 12)); // Filename -LTX -> never double-tagged 有码
            Assert.Equal(0, await HasTag(506, 12)); // User manual deletion -> never re-added
            Assert.Equal(0, await HasTag(507, 12)); // User manual 无码 tag -> never double-tagged 有码
            Assert.Equal(0, await HasTag(508, 12)); // Multi-file with -U sibling -> movie-level doesn't double-tag 有码
            Assert.Equal(0, await HasTag(509, 12)); // Local library -> never inferred 有码

            // Multi-file editions remain strictly per-file
            Assert.Equal("有码", await FileEdition(8));
            Assert.Equal("无码", await FileEdition(9));
        }

        // 3. Browser extension /api/codes/check uses the exact same commercial censored single source
        var historySvc = new DeletedMovieHistoryService(dbPath);
        CodeCheckResponseDto codeCheck = await historySvc.CheckCodesAsync(["SSIS-501", "ZLAB-502", "INDIE-503", "SSIS-504"]);
        Assert.Equal("有码", Assert.Single(codeCheck.Items, i => i.NormalizedCode == "SSIS-501").MosaicEdition);
        Assert.Equal("有码", Assert.Single(codeCheck.Items, i => i.NormalizedCode == "ZLAB-502").MosaicEdition);
        Assert.Null(Assert.Single(codeCheck.Items, i => i.NormalizedCode == "INDIE-503").MosaicEdition);
        Assert.Equal("无码", Assert.Single(codeCheck.Items, i => i.NormalizedCode == "SSIS-504").MosaicEdition);

        // 4. Issue #61 AI timeout diagnostics distinguish connect timeout & show actual proxy mode
        string sysTimeout = AiProviderClient.FormatTimeoutError("拉取模型列表", 30, 15_004, new ProviderNetworkSettingsDto("System", ""));
        Assert.Contains("建连超时", sysTimeout);
        Assert.Contains("Docker", sysTimeout);
        Assert.Contains("系统代理", sysTimeout);

        string directTimeout = AiProviderClient.FormatTimeoutError("AI 请求", 60, 60_100, new ProviderNetworkSettingsDto("Direct", ""));
        Assert.Contains("超时（>60s", directTimeout);
        Assert.Contains("直连", directTimeout);

        string manualTimeout = AiProviderClient.FormatTimeoutError("AI 请求", 25, 31_518, new ProviderNetworkSettingsDto("Manual", "http://user:secret@192.168.1.2:7890"));
        Assert.Contains("建连超时", manualTimeout);
        Assert.Contains("http://192.168.1.2:7890", manualTimeout);
        Assert.DoesNotContain("secret", manualTimeout);
    }

    private sealed class FakeAggregatePlotProvider(
        string name,
        IReadOnlyList<MetadataSearchResult> searchResults,
        Func<MetadataSearchResult, ProviderMetadata?> detailResolver) : IMetadataProvider
    {
        public int DetailCalls { get; private set; }
        public string Name => name;
        public Task<IReadOnlyList<MetadataSearchResult>> SearchAsync(string code, MetadataProviderContext context, CancellationToken cancellationToken) =>
            Task.FromResult(searchResults);
        public Task<ProviderMetadata?> GetMetadataAsync(MetadataSearchResult result, MetadataProviderContext context, CancellationToken cancellationToken)
        {
            DetailCalls++;
            return Task.FromResult(detailResolver(result));
        }
        public Task<IReadOnlyList<MetadataImage>> GetImagesAsync(ProviderMetadata metadata, CancellationToken cancellationToken) =>
            Task.FromResult(metadata.Images);
        public Task<ProviderConnectionResult> TestConnectionAsync(MetadataProviderContext context, CancellationToken cancellationToken) =>
            Task.FromResult(new ProviderConnectionResult(true, name, "ok", 1));
    }

    [Fact]
    public async Task V375V13_FirstSyncFillsDescriptionFromSecondSubProvider_AndSubtitleTaskDedup()
    {
        // 1a. First sync (deep=false): Candidate 1 (JavBus) has NO Description -> MUST continue to Candidate 2 (FANZA) and fill Description!
        var extractor = new MovieNumberExtractor(FindRulesPath());
        var candJavBus = new MetadataSearchResult("JAVBUS", "SNOS-347", "SNOS-347", "Title JB");
        var candFanza = new MetadataSearchResult("FANZA", "snos00347", "SNOS-347", "Title Fanza");
        var providerMissingPlotFirst = new FakeAggregatePlotProvider(
            "MetaTube",
            [candJavBus, candFanza],
            r => r.Provider == "JAVBUS"
                ? new ProviderMetadata("JAVBUS", "SNOS-347", "SNOS-347", "Title JB", Description: null, Director: "Dir", Studio: "S1 NO.1 STYLE", Publisher: null, Series: null, DurationSeconds: 7200, ReleaseDate: "2026-12-01", WebUrl: null, Genres: ["单体"], Actors: ["Actor A"], Images: [new("Poster", "https://img/p.jpg"), new("Fanart", "https://img/f.jpg")], Rating: 4.5m)
                : new ProviderMetadata("FANZA", "snos00347", "SNOS-347", "Title Fanza", Description: "完整剧情简介内容", Director: "Dir", Studio: "S1 NO.1 STYLE", Publisher: null, Series: null, DurationSeconds: 7200, ReleaseDate: "2026-12-01", WebUrl: null, Genres: ["单体"], Actors: ["Actor A"], Images: [new("Poster", "https://img/p.jpg"), new("Fanart", "https://img/f.jpg")], Rating: 4.6m));

        var mgr1 = new ProviderManager(new IMetadataProvider[] { providerMissingPlotFirst }, extractor);
        var composite1 = new CompositeMetadataProvider(mgr1, new AmaneProvider(), new MetaTubeProvider(), new JavBusProvider(), extractor);
        var ctx1 = new MetadataProviderContext(
            MetaTube: SettingsDefaults.Unified.MetaTube with { Enabled = true, BaseUrl = "http://metatube.test/" },
            JavBus: SettingsDefaults.JavBus with { Enabled = false }) {
            DeepRetry = false,
        };
        ProviderMetadata? firstSyncResult = await composite1.GetMetadataAsync(new("Composite", "SNOS-347", "SNOS-347", null), ctx1, CancellationToken.None);
        Assert.NotNull(firstSyncResult);
        Assert.Equal("完整剧情简介内容", firstSyncResult!.Description);
        Assert.Equal(2, providerMissingPlotFirst.DetailCalls);

        // 1b. First sync (deep=false): Candidate 1 ALREADY has Description + core fields -> MUST stop after 1 call (zero slowdown)!
        var providerCompleteFirst = new FakeAggregatePlotProvider(
            "MetaTube",
            [candFanza, candJavBus],
            _ => new ProviderMetadata("FANZA", "snos00347", "SNOS-347", "Title Fanza", Description: "首条即完整简介", Director: "Dir", Studio: "S1 NO.1 STYLE", Publisher: null, Series: null, DurationSeconds: 7200, ReleaseDate: "2026-12-01", WebUrl: null, Genres: ["单体"], Actors: ["Actor A"], Images: [new("Poster", "https://img/p.jpg"), new("Fanart", "https://img/f.jpg")], Rating: 4.6m));
        var mgr2 = new ProviderManager(new IMetadataProvider[] { providerCompleteFirst }, extractor);
        var composite2 = new CompositeMetadataProvider(mgr2, new AmaneProvider(), new MetaTubeProvider(), new JavBusProvider(), extractor);
        ProviderMetadata? fastResult = await composite2.GetMetadataAsync(new("Composite", "SNOS-347", "SNOS-347", null), ctx1, CancellationToken.None);
        Assert.NotNull(fastResult);
        Assert.Equal("首条即完整简介", fastResult!.Description);
        Assert.Equal(1, providerCompleteFirst.DetailCalls);

        // 1c. Deep search targeting Description skips JavBus (unsupported) -> RemainingProviders MUST NOT falsely list JavBus!
        var emptyMetaTube = new FakeAggregatePlotProvider("MetaTube", [], _ => null);
        var dummyJavBus = new FakeAggregatePlotProvider("JavBus", [], _ => null);
        var mgr3 = new ProviderManager(new IMetadataProvider[] { emptyMetaTube, dummyJavBus }, extractor);
        var composite3 = new CompositeMetadataProvider(mgr3, new AmaneProvider(), new MetaTubeProvider(), new JavBusProvider(), extractor);
        MetadataCompletion? capturedCompletion = null;
        var ctxDeepDesc = new MetadataProviderContext(
            MetaTube: SettingsDefaults.Unified.MetaTube with { Enabled = true, BaseUrl = "http://metatube.test/" },
            JavBus: SettingsDefaults.JavBus with { Enabled = true }) {
            DeepRetry = true,
            MissingFieldsHint = new HashSet<string>(["Description"], StringComparer.OrdinalIgnoreCase),
            Completion = c => capturedCompletion = c,
        };
        ProviderMetadata? emptyDeepResult = await composite3.GetMetadataAsync(new("Composite", "MIDA-888", "MIDA-888", null), ctxDeepDesc, CancellationToken.None);
        Assert.Null(emptyDeepResult);
        Assert.NotNull(capturedCompletion);
        Assert.True(capturedCompletion!.Exhausted);
        Assert.DoesNotContain("JavBus", capturedCompletion.RemainingProviders);

        // 2. SubtitleSync deduplication: when an active SubtitleSync task already exists, PostScan / Manual / Scheduled NEVER create duplicates!
        string now = DateTimeOffset.UtcNow.ToString("O");
        string libDir = Path.Combine(tempDir, "lib-sub-dedup");
        Directory.CreateDirectory(libDir);
        string v1 = Path.Combine(libDir, "SNOS-347.mp4");
        await File.WriteAllTextAsync(v1, "v");

        await using (var conn = await InitAndOpenAsync()) {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                INSERT INTO Libraries(Id, Name, LibraryType, IsEnabled, AvailabilityStatus, CreatedAt, UpdatedAt)
                VALUES (1, '标准库', 'Standard', 1, 'Online', '{now}', '{now}');
                INSERT INTO Movies(Id, Code, Title, IsScraped, ImportedAt, CreatedAt, UpdatedAt)
                VALUES (701, 'SNOS-347', 'Sub Dedup Test', 1, '{now}', '{now}', '{now}');
                INSERT INTO MediaFiles(Id, LibraryId, MovieId, FilePath, NormalizedPath, FileName, MediaType, ExistsState, IsPrimary, CreatedAt, UpdatedAt)
                VALUES (1, 1, 701, $v1, $v1, 'SNOS-347.mp4', 'Video', 'Present', 1, '{now}', '{now}');
                INSERT INTO AppSettings(Key, ValueJson, ValueType, UpdatedAt)
                VALUES ('scan.autoDownloadSubtitles', 'true', 'boolean', '{now}')
                ON CONFLICT(Key) DO UPDATE SET ValueJson=excluded.ValueJson;
                INSERT INTO Tasks(Id, TaskType, Status, Stage, Provider, Progress, TotalItems, CompletedItems, CreatedAt, UpdatedAt)
                VALUES (9001, 'SubtitleSync', 'Running', 'Running', 'SubtitleCat', 10, 5, 1, '{now}', '{now}');
                """;
            cmd.Parameters.AddWithValue("$v1", v1);
            await cmd.ExecuteNonQueryAsync();
        }

        var locator = new FfmpegLocator(dbPath, tempDir, searchEnvironmentPath: false);
        var resolver = new MediaStoragePathResolver(dbPath, tempDir, Path.Combine(tempDir, "storage"));
        var videoSubs = new VideoSubtitleService(dbPath, locator, new FfmpegPluginSettingsService(dbPath, locator), new ResourceAccessTicketService(), resolver);
        var subSync = new SubtitleCatSyncService(dbPath, videoSubs, new MetadataProviderSettingsService(dbPath), new TaskLogService(dbPath));

        await subSync.TriggerPostScanSubtitleSyncIfEnabledAsync([1], CancellationToken.None);
        SubtitleBatchCompleteLaunchResultDto manualLaunch = await subSync.StartBatchAsync(new SubtitleBatchCompleteStartCommand(LibraryId: 1), CancellationToken.None);
        Assert.Equal(9001L, manualLaunch.TaskId);
        Assert.Equal(0, manualLaunch.TotalCount);
        Assert.Contains("9001", manualLaunch.Message);

        var planStore = new AutomationPlanStore(dbPath);
        await planStore.EnsureBuiltInPlansAsync();
        AutomationPlan schedPlan = Assert.Single(await planStore.ReadPlansAsync(), p => p.PlanKey == AutomationSchedulerCore.SubtitleAutoSyncPlanKey);
        AutomationSchedule schedRow = Assert.Single(schedPlan.Schedules);
        long? schedTaskId = await subSync.ExecuteScheduledAsync(schedPlan, schedRow, CancellationToken.None);
        Assert.Equal(9001L, schedTaskId);

        await using var check = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        await check.OpenAsync();
        await using var countCmd = check.CreateCommand();
        countCmd.CommandText = "SELECT COUNT(*) FROM Tasks WHERE TaskType='SubtitleSync'";
        Assert.Equal(1L, Convert.ToInt64(await countCmd.ExecuteScalarAsync()));

        // 3. Amateur actor handle resolution during MetadataWriteService.ApplyAsync MUST query real `Images` table (never `ActorImageAssets`)
        await using (var setup = new SqliteConnection($"Data Source={dbPath};Pooling=False")) {
            await setup.OpenAsync();
            await using var cmd = setup.CreateCommand();
            cmd.CommandText = $"""
                INSERT INTO Movies(Id, Code, Title, IsScraped, ImportedAt, CreatedAt, UpdatedAt)
                VALUES (702, '300MIUM-1462', 'Amateur Handle Crash Regression', 0, '{now}', '{now}', '{now}');
                INSERT INTO Tasks(Id, TaskType, Status, Stage, Provider, Progress, TotalItems, CompletedItems, CreatedAt, UpdatedAt, CurrentMovieId)
                VALUES (9002, 'Sync', 'WritingMetadata', 'WritingMetadata', 'MetaTube', 80, 1, 0, '{now}', '{now}', 702);
                """;
            await cmd.ExecuteNonQueryAsync();
        }
        var amateurMeta = new ProviderMetadata(
            "MetaTube", "300MIUM-1462", "300MIUM-1462", "300MIUM-1462 Title", "Plot",
            null, "SIRO", null, null, 3600, "2026-12-01", null, ["素人"],
            Actors: [], Images: []) {
            SkippedAmateurActors = ["友里さん"],
        };
        string appliedAmateur = await new MetadataWriteService(dbPath).ApplyAsync(
            9002, new SyncMovie(702, "300MIUM-1462", "300MIUM-1462", null, null, 0, null, null),
            amateurMeta, new([], null, []), overwrite: false, CancellationToken.None);
        Assert.NotNull(appliedAmateur);
    }

    [Fact]
    public async Task V375V14_GluedDomain_NoResultCrossEntryInvariant_DeletionHelper_AndGifLayoutNoLoop()
    {
        // 1. Glued domain prefix stripping (COMSTART-673 regression) + TLD non-regression
        var extractor = new MovieNumberExtractor(FindRulesPath());
        Assert.Equal("START-673", extractor.Extract("hhd800.comSTART-673.mp4").NormalizedNumber);
        Assert.Equal("START-673", MovieCodeNormalizer.Normalize("hhd800.comSTART-673.mp4"));
        Assert.Equal("MIDA-888", extractor.Extract("123av.netMIDA-888-C.mp4").NormalizedNumber);
        Assert.Equal("MIDA-888", MovieCodeNormalizer.Normalize("123av.netMIDA-888-C.mp4"));
        Assert.Equal("FC2-PPV-1234567", extractor.Extract("site.xyzFC2-PPV-1234567.mp4").NormalizedNumber);
        Assert.Equal("START-673", extractor.Extract("hhd800.comSTART673.mp4").NormalizedNumber);
        Assert.Equal("CLUB-812", extractor.Extract("CLUB-812.mp4").NormalizedNumber);
        Assert.Equal("GG-253", extractor.Extract("GG-253.mp4").NormalizedNumber);
        Assert.Null(extractor.Extract("abc.gg123.mp4").NormalizedNumber);
        Assert.Null(extractor.Extract("www.site.club-123.mp4").NormalizedNumber);

        string root = tempDir;
        string libDir = Path.Combine(root, "lib1");
        string libDir2 = Path.Combine(root, "lib2");
        string libDir3 = Path.Combine(root, "lib3");
        string storageRoot = Path.Combine(root, "storage");
        Directory.CreateDirectory(libDir);
        Directory.CreateDirectory(libDir2);
        Directory.CreateDirectory(libDir3);
        Directory.CreateDirectory(storageRoot);
        string now = DateTimeOffset.UtcNow.ToString("O");

        string v1 = Path.Combine(libDir, "AUTO-001.mp4");
        string v2 = Path.Combine(libDir, "REAL-002.mp4");
        string v3 = Path.Combine(libDir, "DONE-003.mp4");
        string v4 = Path.Combine(libDir, "MISS-004.mp4");
        string v5 = Path.Combine(libDir2, "CINE-005.mp4");
        string v6 = Path.Combine(libDir3, "PRED-824.mp4");
        string v7 = Path.Combine(libDir3, "START-404.mp4");
        foreach (string f in new[] { v1, v2, v3, v5, v6, v7 }) File.WriteAllBytes(f, [1, 2, 3, 4]);

        string poster3 = Path.Combine(storageRoot, "DONE-003", "poster.jpg");
        string fanart3 = Path.Combine(storageRoot, "DONE-003", "fanart.jpg");
        string nfo3 = Path.Combine(storageRoot, "DONE-003", "DONE-003.nfo");
        Directory.CreateDirectory(Path.GetDirectoryName(poster3)!);
        File.WriteAllBytes(poster3, [0xFF, 0xD8, 0xFF]);
        File.WriteAllBytes(fanart3, [0xFF, 0xD8, 0xFF]);
        File.WriteAllText(nfo3, "<movie><title>DONE-003</title></movie>");

        string predDir = Path.Combine(storageRoot, "PRED-824", "extrafanart");
        string startDir = Path.Combine(storageRoot, "START-404", "extrafanart");
        Directory.CreateDirectory(predDir);
        Directory.CreateDirectory(startDir);
        string predGif1 = Path.Combine(predDir, "PRED-824-user-20261226113330008-da9a.webp");
        string predGif2 = Path.Combine(predDir, "PRED-824.webp");
        string startGif = Path.Combine(startDir, "START-404-user-20261228154717379-b400.webp");
        File.WriteAllBytes(predGif1, [0x52, 0x49, 0x46, 0x46]);
        File.WriteAllBytes(predGif2, [0x52, 0x49, 0x46, 0x47]);
        File.WriteAllBytes(startGif, [0x52, 0x49, 0x46, 0x48]);

        await using (var conn = await InitAndOpenAsync()) {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                INSERT INTO Libraries(Id, Name, LibraryType, StorageType, IsEnabled, AvailabilityStatus, IsFolder, IsReadOnlySidecar, IsTmdbMovie, IsPublicSpace, CreatedAt, UpdatedAt)
                VALUES
                  (1, '标准库', 'Standard', 'local', 1, 'Online', 0, 0, 0, 0, '{now}', '{now}'),
                  (2, '隐藏院线库', 'Local', 'local', 1, 'Online', 0, 0, 1, 0, '{now}', '{now}');
                INSERT INTO LibraryFolders(LibraryId, FolderPath, NormalizedPath, IsEnabled, CreatedAt, UpdatedAt)
                VALUES (1, $libDir, $libDir, 1, '{now}', '{now}'), (2, $libDir2, $libDir2, 1, '{now}', '{now}');
                INSERT INTO Movies(Id, Code, Title, Description, ReleaseDate, DurationSeconds, IsScraped, NfoPath, ImportedAt, CreatedAt, UpdatedAt)
                VALUES
                  (1, 'AUTO-001', 'Auto Suppressed Missing Desc', '', '2026-01-01', 3600, 1, $nfo3, '{now}', '{now}', '{now}'),
                  (2, 'REAL-002', 'Real Missing Desc', '', '2026-01-01', 3600, 1, $nfo3, '{now}', '{now}', '{now}'),
                  (3, 'DONE-003', 'Complete With Stale Attempts', 'Full plot', '2026-01-01', 3600, 1, $nfo3, '{now}', '{now}', '{now}'),
                  (4, 'MISS-004', 'Missing File Video', '', '2026-01-01', 3600, 1, NULL, '{now}', '{now}', '{now}'),
                  (5, 'CINE-005', 'Cinema NonPublic Library Movie', '', '2026-01-01', 3600, 1, NULL, '{now}', '{now}', '{now}');
                INSERT INTO Studios(Id, Name, NormalizedName) VALUES (1, 'StudioA', 'studioa');
                INSERT INTO Actors(Id, Name, NormalizedName, CreatedAt, UpdatedAt) VALUES (1, 'ActorA', 'actora', '{now}', '{now}');
                INSERT INTO Genres(Id, Name, NormalizedName) VALUES (1, 'GenreA', 'genrea');
                INSERT INTO MovieStudios(MovieId, StudioId) VALUES (1,1),(2,1),(3,1);
                INSERT INTO MovieActors(MovieId, ActorId) VALUES (1,1),(2,1),(3,1);
                INSERT INTO MovieGenres(MovieId, GenreId) VALUES (1,1),(2,1),(3,1);
                INSERT INTO Images(MovieId, ImageType, FilePath, IsPrimary, Ownership, CreatedAt, UpdatedAt)
                VALUES
                  (1, 'Poster', $p3, 1, 'Provider', '{now}', '{now}'),
                  (1, 'Fanart', $f3, 0, 'Provider', '{now}', '{now}'),
                  (2, 'Poster', $p3, 1, 'Provider', '{now}', '{now}'),
                  (2, 'Fanart', $f3, 0, 'Provider', '{now}', '{now}'),
                  (3, 'Poster', $p3, 1, 'Provider', '{now}', '{now}'),
                  (3, 'Fanart', $f3, 0, 'Provider', '{now}', '{now}');
                INSERT INTO MediaFiles(Id, MovieId, LibraryId, FilePath, NormalizedPath, FileName, MediaType, IsPrimary, ExistsState, FileSize, CreatedAt, UpdatedAt)
                VALUES
                  (1, 1, 1, $v1, $v1, 'AUTO-001.mp4', 'Video', 1, 'Present', 100, '{now}', '{now}'),
                  (2, 2, 1, $v2, $v2, 'REAL-002.mp4', 'Video', 1, 'Present', 100, '{now}', '{now}'),
                  (3, 3, 1, $v3, $v3, 'DONE-003.mp4', 'Video', 1, 'Present', 100, '{now}', '{now}'),
                  (4, 4, 1, $v4, $v4, 'MISS-004.mp4', 'Video', 1, 'Missing', 100, '{now}', '{now}'),
                  (5, 5, 2, $v5, $v5, 'CINE-005.mp4', 'Video', 1, 'Present', 100, '{now}', '{now}');
                INSERT INTO AppSettings(Key, ValueJson, ValueType, UpdatedAt)
                VALUES ('mediaStorage.rootPath', $srJson, 'string', '{now}')
                ON CONFLICT(Key) DO UPDATE SET ValueJson=excluded.ValueJson;
                """;
            cmd.Parameters.AddWithValueSafe("$libDir", libDir);
            cmd.Parameters.AddWithValueSafe("$libDir2", libDir2);
            cmd.Parameters.AddWithValueSafe("$p3", poster3);
            cmd.Parameters.AddWithValueSafe("$f3", fanart3);
            cmd.Parameters.AddWithValueSafe("$nfo3", nfo3);
            cmd.Parameters.AddWithValueSafe("$v1", v1);
            cmd.Parameters.AddWithValueSafe("$v2", v2);
            cmd.Parameters.AddWithValueSafe("$v3", v3);
            cmd.Parameters.AddWithValueSafe("$v4", v4);
            cmd.Parameters.AddWithValueSafe("$v5", v5);
            cmd.Parameters.AddWithValueSafe("$srJson", System.Text.Json.JsonSerializer.Serialize(storageRoot));
            await cmd.ExecuteNonQueryAsync();
            await MetadataHealthRules.WriteEnabledFieldsAsync(conn, null, [.. MetadataHealthRules.DefaultEnabledFields, "description"]);
            await MetadataHealthRules.WriteHideRepeatedNoResultAsync(conn, null, true);
        }

        // Record 3 normal no-result attempts for movie 1 (incomplete), movie 3 (already complete), and movie 4 (missing video)
        for (int i = 0; i < 3; i++) {
            await MetadataHealthRules.RecordNoResultAttemptAsync(dbPath, 1, "normal");
            await MetadataHealthRules.RecordNoResultAttemptAsync(dbPath, 3, "normal");
            await MetadataHealthRules.RecordNoResultAttemptAsync(dbPath, 4, "normal");
        }

        // 2. 4-Way Cross-Entry Invariant Check: Dashboard == RefreshCounts == HealthReader == MovieWall == SmartOrg == Maintenance
        var resolver = new MediaStoragePathResolver(dbPath, root);
        MetadataHealthSummary health = await MetadataHealthReader.ReadAsync(dbPath, await resolver.GetSettingsAsync());
        DashboardDto dash = await ProductReader.ReadDashboardAsync(dbPath, "http://127.0.0.1:47831", health);
        DashboardDto refreshed = await ProductReader.RefreshDashboardCountsAsync(dbPath, dash);

        // Cinema library (IsTmdbMovie=1, IsPublicSpace=0) must be excluded from dashboard library & movie counts!
        Assert.Equal(1, dash.LibraryCount);
        Assert.Equal(3, dash.MovieCount);
        // Only Movie 1 qualifies as active incomplete auto-suppressed (NOT Movie 3 which is complete, NOT Movie 4 which is missing)
        Assert.Equal(1, health.AutoSuppressedCount);
        Assert.Equal(1, dash.MetadataHealth.AutoSuppressedCount);
        Assert.Equal(1, refreshed.MetadataHealth.AutoSuppressedCount);
        Assert.True(refreshed.MetadataHealth.HideRepeatedNoResult);
        // Incomplete count & per-field description missing count MUST both equal 1 (Movie 2 only!)
        Assert.Equal(1, health.IncompleteMovies);
        Assert.Equal(1, dash.MetadataHealth.IncompleteMovies);
        Assert.Equal(1, health.Fields.Single(f => f.Key == "description").Missing);

        IReadOnlyList<long> wallIncomplete = await ProductReader.ReadAdvancedSearchMovieIdsAsync(
            dbPath, "", null, null, null, null, null, null, null, null, 0, "all", "all", "all", "incomplete", null, "newest");
        Assert.Equal([2L], wallIncomplete);

        IReadOnlyList<long> wallMissingDesc = await ProductReader.ReadAdvancedSearchMovieIdsAsync(
            dbPath, "", null, null, null, null, null, null, null, null, 0, "all", "all", "all", "missing-description", null, "newest");
        Assert.Equal([2L], wallMissingDesc);

        // Physical missing media must NEVER be hidden by HideRepeatedNoResult!
        IReadOnlyList<long> wallMissingMedia = await ProductReader.ReadAdvancedSearchMovieIdsAsync(
            dbPath, "", null, null, null, null, null, null, null, null, 0, "all", "all", "all", "missing-media", null, "newest");
        Assert.Equal([4L], wallMissingMedia);

        SmartOrganizationReader.Invalidate(dbPath);
        SmartOrganizationReportDto smart = await SmartOrganizationReader.ReadAsync(dbPath, null, 100, forceRefresh: true);
        IReadOnlyList<SmartOrganizationIssueDto> ignoredMeta = smart.IgnoredMetadataIssues ?? [];
        Assert.Contains(ignoredMeta, i => i.MovieId == 1 && i.IgnoreReason == "auto-no-result");
        Assert.DoesNotContain(ignoredMeta, i => i.MovieId == 5);
        Assert.Equal(1, smart.Categories.Single(c => c.Key == "metadata").Count);

        IReadOnlyList<MaintenanceIssueDto> maintIssues = await MaintenanceReader.ReadMovieIssuesAsync(dbPath);
        Assert.DoesNotContain(maintIssues, i => i.MovieId == 1);
        Assert.DoesNotContain(maintIssues, i => i.MovieId == 5);
        Assert.Contains(maintIssues, i => i.MovieId == 2 && i.Category == "简介缺失");

        // 3. StorageLayoutMigrationService: GIF / -user- already in extrafanart/ must stay AlreadyCompliant (0 loop, 0 fake conflict)
        await using (var conn = new SqliteConnection($"Data Source={dbPath};Pooling=False")) {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                INSERT INTO Libraries(Id, Name, LibraryType, StorageType, IsEnabled, AvailabilityStatus, IsFolder, IsReadOnlySidecar, IsTmdbMovie, IsPublicSpace, CreatedAt, UpdatedAt)
                VALUES (3, '动图测试库', 'Standard', 'local', 1, 'Online', 0, 0, 0, 0, '{now}', '{now}');
                INSERT INTO LibraryFolders(LibraryId, FolderPath, NormalizedPath, IsEnabled, CreatedAt, UpdatedAt) VALUES (3, $libDir3, $libDir3, 1, '{now}', '{now}');
                INSERT INTO Movies(Id, Code, Title, IsScraped, ImportedAt, CreatedAt, UpdatedAt)
                VALUES (6, 'PRED-824', 'PRED-824', 1, '{now}', '{now}', '{now}'),
                       (7, 'START-404', 'START-404', 1, '{now}', '{now}', '{now}');
                INSERT INTO MediaFiles(Id, MovieId, LibraryId, FilePath, NormalizedPath, FileName, MediaType, IsPrimary, ExistsState, FileSize, CreatedAt, UpdatedAt)
                VALUES (6, 6, 3, $v6, $v6, 'PRED-824.mp4', 'Video', 1, 'Present', 100, '{now}', '{now}'),
                       (7, 7, 3, $v7, $v7, 'START-404.mp4', 'Video', 1, 'Present', 100, '{now}', '{now}');
                INSERT INTO Images(MovieId, ImageType, FilePath, IsPrimary, Ownership, CreatedAt, UpdatedAt)
                VALUES (6, 'GIF', $g1, 0, 'User', '{now}', '{now}'),
                       (6, 'GIF', $g2, 0, 'Provider', '{now}', '{now}'),
                       (7, 'GIF', $g3, 0, 'User', '{now}', '{now}');
                """;
            cmd.Parameters.AddWithValueSafe("$libDir3", libDir3);
            cmd.Parameters.AddWithValueSafe("$v6", v6);
            cmd.Parameters.AddWithValueSafe("$v7", v7);
            cmd.Parameters.AddWithValueSafe("$g1", predGif1);
            cmd.Parameters.AddWithValueSafe("$g2", predGif2);
            cmd.Parameters.AddWithValueSafe("$g3", startGif);
            await cmd.ExecuteNonQueryAsync();
        }
        var migrationSvc = new StorageLayoutMigrationService(dbPath, resolver, new TaskLogService(dbPath));
        StorageLayoutMigrationPreviewDto gifPreview = await migrationSvc.PreviewAsync(
            new StorageLayoutMigrationPreviewCommand(LibraryId: 3, TargetMode: "centralized", IncludeVideos: false));
        Assert.Equal(0, gifPreview.ActionableMovies);
        Assert.Equal(0, gifPreview.AutoMergedAssets);
        Assert.Equal(2, gifPreview.AlreadyCompliantMovies);

        // 4. Unified DeleteMoviesByIdsInTransactionAsync leaves zero orphan ExternalIds
        await using (var conn = new SqliteConnection($"Data Source={dbPath};Pooling=False")) {
            await conn.OpenAsync();
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync();
            await SqliteQueryHelpers.ExecuteAsync(conn, tx,
                "INSERT INTO ExternalIds(EntityType, EntityId, Provider, ExternalId) VALUES('Movie', 7, 'MetaTube', 'START-404')",
                CancellationToken.None);
            int deleted = await SqliteQueryHelpers.DeleteMoviesByIdsInTransactionAsync(conn, tx, [7L]);
            Assert.Equal(1, deleted);
            long orphanExt = await SqliteQueryHelpers.ScalarLongAsync(conn, tx,
                "SELECT COUNT(*) FROM ExternalIds WHERE EntityType='Movie' AND EntityId=7");
            Assert.Equal(0L, orphanExt);
            await tx.CommitAsync();
        }
    }

    private static string FindRulesPath()
    {
        for (DirectoryInfo? current = new(AppContext.BaseDirectory); current is not null; current = current.Parent) {
            string file = Path.Combine(current.FullName, "backend", "LocalMediaManager.Bridge", "movie-number-rules.json");
            if (File.Exists(file)) return file;
        }
        throw new FileNotFoundException("movie-number-rules.json");
    }
}
