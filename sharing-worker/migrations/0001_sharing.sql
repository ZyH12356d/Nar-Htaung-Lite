CREATE TABLE collections (
    id INTEGER PRIMARY KEY,
    code TEXT NOT NULL UNIQUE,
    owner_id TEXT NOT NULL,
    owner_name TEXT NOT NULL,
    source_collection_id TEXT NOT NULL,
    request_id TEXT NOT NULL,
    name TEXT NOT NULL,
    UNIQUE (owner_id, request_id)
);

CREATE INDEX collections_by_owner ON collections (owner_id, id DESC);

CREATE TABLE songs (
    id INTEGER PRIMARY KEY,
    video_id TEXT NOT NULL UNIQUE
);

CREATE TABLE collection_songs (
    collection_id INTEGER NOT NULL REFERENCES collections (id) ON DELETE CASCADE,
    song_id INTEGER NOT NULL REFERENCES songs (id),
    position INTEGER NOT NULL CHECK (position >= 0),
    PRIMARY KEY (collection_id, song_id)
);

CREATE INDEX collection_songs_by_song ON collection_songs (song_id);
CREATE INDEX collection_songs_by_position ON collection_songs (collection_id, position);

-- Also runs for links removed by the collection's cascading delete.
CREATE TRIGGER delete_unshared_song
AFTER DELETE ON collection_songs
BEGIN
    DELETE FROM songs
    WHERE id = OLD.song_id
      AND NOT EXISTS (SELECT 1 FROM collection_songs WHERE song_id = OLD.song_id);
END;
