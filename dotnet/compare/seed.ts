// seed.ts <dir> <images...>: a database from before groups (as the first
// migration left it) with these pictures, oldest first, for both servers to start from.
import { Database } from "bun:sqlite";
import { copyFileSync, mkdirSync } from "node:fs";
import { basename } from "node:path";

const [dir, ...files] = process.argv.slice(2);
mkdirSync(`${dir}/data`, { recursive: true });
mkdirSync(`${dir}/images`, { recursive: true });
const db = new Database(`${dir}/data/lgtm.db`);
db.run(
  "CREATE TABLE ghUser (key TEXT PRIMARY KEY, githubId TEXT NOT NULL UNIQUE, login TEXT NOT NULL)",
);
db.run(
  "CREATE TABLE lImage (id INTEGER PRIMARY KEY AUTOINCREMENT, fileName TEXT NOT NULL UNIQUE, userKey TEXT NOT NULL, createdAt INTEGER NOT NULL, width INTEGER, height INTEGER)",
);
db.run("INSERT INTO ghUser VALUES ('k1', '1', 'one'), ('k2', '2', 'two')");
let at = 1_700_000_000_000;
files.sort().forEach((f, i) => {
  copyFileSync(f, `${dir}/images/${basename(f)}`);
  db.run("INSERT INTO lImage (fileName, userKey, createdAt) VALUES (?, ?, ?)", [
    basename(f),
    i % 3 ? "k1" : "k2",
    at++,
  ]);
});
db.close();
console.log(`${files.length} pictures`);
