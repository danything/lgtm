/**
 * The built image's grouping: an upload wakes the grouping worker, which runs
 * onnxruntime's native library from beside the executable, and the picture
 * lands in a group on the top page. `seed`, after the app has made its DB,
 * signs an account in by writing it into the DB at DB_PATH (the app's data/).
 * Without an argument it checks against BASE_URL (default localhost:3000).
 */
import { readFileSync } from "node:fs";

import { Database } from "bun:sqlite";

const GROUPS = [
  "person",
  "food",
  "anime",
  "screen",
  "cat",
  "dog",
  "animal",
  "other",
];

const BASE_URL = process.env.BASE_URL ?? "http://localhost:3000";
const cookie = "key=ci";

if (process.argv[2] === "seed") {
  const db = new Database(process.env.DB_PATH ?? "data/lgtm.db");
  db.run("INSERT INTO ghUser (key, githubId, login) VALUES ('ci', '0', 'ci')");
  db.close();
  process.exit(0);
}

const form = new FormData();
form.append(
  "files",
  new File([readFileSync("tests/fixtures/frames-96x64.webp")], "a.webp", {
    type: "image/webp",
  }),
);
const up = await fetch(`${BASE_URL}/lgtm/upload`, {
  method: "POST",
  body: form,
  headers: { cookie, origin: BASE_URL },
});
if (!up.ok) throw new Error(`upload: ${up.status} ${await up.text()}`);
const [name] = ((await up.json()) as { files: string[] }).files;

for (const until = Date.now() + 60_000; Date.now() < until;) {
  for (const key of GROUPS) {
    const r = await fetch(`${BASE_URL}/lgtm/images?group=${key}`);
    if (!r.ok) throw new Error(`images: ${r.status}`);
    if (((await r.json()) as { name: string }[]).some((i) => i.name === name)) {
      console.log(`grouped as ${key}`);
      process.exit(0);
    }
  }
  await Bun.sleep(500);
}
throw new Error("not grouped in 60s");
