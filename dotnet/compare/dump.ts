// dump.ts <lgtm.db>: what grouping left, one line per picture, for diffing two servers' files.
import { Database } from "bun:sqlite";

const db = new Database(process.argv[2], { readonly: true });
const tags = new Map<number, string[]>();
for (const t of db
  .query(
    "SELECT imageId, tag, score FROM lImageTag ORDER BY imageId, score DESC, tag",
  )
  .all() as { imageId: number; tag: string; score: number }[])
  tags.set(t.imageId, [...(tags.get(t.imageId) ?? []), `${t.tag}=${t.score}`]);
const rows = db
  .query(
    "SELECT id, fileName, width, height, grp, scene, dupKey, hex(embedding) AS e FROM lImage ORDER BY id",
  )
  .all() as Record<string, unknown>[];
for (const r of rows)
  console.log(
    [
      r.id,
      r.fileName,
      r.width,
      r.height,
      r.grp,
      r.scene,
      r.dupKey,
      Bun.hash(String(r.e)),
      (tags.get(r.id as number) ?? []).join(" "),
    ].join("\t"),
  );
console.log(
  `user_version ${(db.query("PRAGMA user_version").get() as { user_version: number }).user_version}`,
);
