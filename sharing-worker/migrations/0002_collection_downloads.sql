ALTER TABLE collections ADD COLUMN download_count INTEGER NOT NULL DEFAULT 0 CHECK (download_count >= 0);
ALTER TABLE collections ADD COLUMN is_listed INTEGER NOT NULL DEFAULT 0 CHECK (is_listed IN (0, 1));

CREATE INDEX collections_by_download_count ON collections (download_count DESC, id DESC)
WHERE is_listed = 1 AND download_count > 0;

CREATE TABLE collection_downloads (
    collection_id INTEGER NOT NULL REFERENCES collections (id) ON DELETE CASCADE,
    receipt TEXT NOT NULL,
    PRIMARY KEY (collection_id, receipt)
) WITHOUT ROWID;

CREATE TRIGGER count_collection_download
AFTER INSERT ON collection_downloads
BEGIN
    UPDATE collections SET download_count = download_count + 1 WHERE id = NEW.collection_id;
END;
