-- Schema 52: Native TMDB Cinema Movie Library (MovieTmdb) + Single-DB Public/Private Space Isolation.
-- Preserves the historical Libraries.LibraryType CHECK constraint ('Standard' / 'Local') by storing
-- MovieTmdb libraries as LibraryType='Local' with IsTmdbMovie=1, keeping all JAV Standard queries,
-- health checks, deleted-code ledgers, and actor recalibration rules 100% isolated.
ALTER TABLE Libraries ADD COLUMN IsTmdbMovie INTEGER NOT NULL DEFAULT 0;
ALTER TABLE Libraries ADD COLUMN IsPublicSpace INTEGER NOT NULL DEFAULT 0;
ALTER TABLE Movies ADD COLUMN TmdbId INTEGER;
ALTER TABLE Movies ADD COLUMN TmdbMediaType TEXT;
ALTER TABLE Actors ADD COLUMN TmdbPersonId INTEGER;

CREATE INDEX IF NOT EXISTS IX_Libraries_PublicSpace
    ON Libraries(IsPublicSpace, IsEnabled);
CREATE INDEX IF NOT EXISTS IX_Movies_TmdbId
    ON Movies(TmdbId);
CREATE INDEX IF NOT EXISTS IX_Actors_TmdbPersonId
    ON Actors(TmdbPersonId);

INSERT INTO DatabaseMetadata(Key, Value) VALUES('SchemaVersion', '52')
ON CONFLICT(Key) DO UPDATE SET Value = excluded.Value;
