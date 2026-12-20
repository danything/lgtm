// compare.ts <a> <b>: the same requests to the Bun server (a) and the .NET one
// (b), once both have grouped every picture; any difference is printed and fails.
const [a, b] = process.argv.slice(2);
const groups = [
  "person",
  "food",
  "anime",
  "screen",
  "cat",
  "dog",
  "animal",
  "other",
];
const scenes = ["selfie", "group", "outfit", "live", "drink", "pose", "rest"];

async function get(base: string, path: string, init?: RequestInit) {
  const res = await fetch(base + path, { redirect: "manual", ...init });
  const type = res.headers.get("content-type") ?? "";
  const bytes = new Uint8Array(await res.arrayBuffer());
  const text = new TextDecoder().decode(bytes);
  // Pictures by size and a hash, not as text.
  const body = type.includes("json")
    ? JSON.stringify(JSON.parse(text))
    : type.startsWith("image/")
      ? `${bytes.length} bytes ${Bun.hash(bytes)}`
      : text;
  return {
    status: res.status,
    type: type.split(";")[0],
    cache: res.headers.get("cache-control"),
    location: res.headers.get("location"),
    body,
  };
}

/** Every top picture, paged as the gallery pages. */
async function all(base: string, query: string) {
  const out: unknown[] = [];
  for (let offset = 0; ; offset += 30) {
    const page = await (
      await fetch(`${base}/lgtm/images?offset=${offset}&${query}`)
    ).json();
    out.push(...page);
    if (page.length < 30) return out;
  }
}

/** Grouped: every picture on the top is in some group. */
async function settled(base: string) {
  const total = (await all(base, "")).length;
  let grouped = 0;
  for (const g of groups) grouped += (await all(base, `group=${g}`)).length;
  return total > 0 && grouped === total;
}

for (let i = 0; ; i++) {
  if (
    (await settled(a).catch(() => false)) &&
    (await settled(b).catch(() => false))
  )
    break;
  if (i > 600) throw new Error("not grouped after 10 minutes");
  await Bun.sleep(1000);
}

const paths = [
  "/api/health",
  "/sitemap.xml",
  "/lgtm/images",
  "/lgtm/images?offset=5&limit=7",
  "/lgtm/images?limit=0",
  "/lgtm/images?limit=999",
  "/lgtm/images?offset=-3&limit=2.9",
  "/lgtm/images?limit=abc",
  "/lgtm/images?group=nope",
  "/lgtm/images?find=true",
  "/lgtm/images?find=true&folder=none",
  "/lgtm/images?q=",
  "/lgtm/images?q=%E7%8C%AB",
  "/lgtm/images?q=%E3%81%AD%E3%81%93%20%E5%A4%9C%E6%99%AF",
  "/lgtm/images?q=%E3%83%A9%E3%83%BC",
  "/lgtm/images?q=zzzz",
  "/images/nope.webp",
  "/images/..%2Fdata%2Flgtm.db",
  "/api/health/",
  ...groups.flatMap((g) => [
    `/lgtm/images?group=${g}`,
    `/lgtm/images?group=${g}&offset=2&limit=3`,
  ]),
  ...scenes.map((s) => `/lgtm/images?group=person&scene=${s}`),
];
const words = [
  "猫",
  "犬",
  "人",
  "笑顔",
  "ピース",
  "ラーメン",
  "夜景",
  "海",
  "空",
  "車",
  "花",
  "文字",
  "画面",
  "アニメ",
  "ねこ",
  "ﾈｺ",
  "ＰＣ",
];
paths.push(...words.map((w) => `/lgtm/images?q=${encodeURIComponent(w)}`));
const first = JSON.parse((await get(a, "/lgtm/images?limit=3")).body) as {
  name: string;
}[];
paths.push(...first.map((i) => `/images/${i.name}`));

let failed = 0;
for (const path of paths)
  for (const cookie of [undefined, "key=k1"]) {
    const init = cookie ? { headers: { cookie } } : undefined;
    const [x, y] = await Promise.all([get(a, path, init), get(b, path, init)]);
    // Each server names itself in the sitemap.
    const own = (r: typeof x, base: string) =>
      JSON.stringify(r).replaceAll(new URL(base).host, "HOST");
    if (own(x, a) !== own(y, b)) {
      failed++;
      console.log(
        `✗ ${path} ${cookie ?? ""}\n  a ${JSON.stringify(x).slice(0, 400)}\n  b ${JSON.stringify(y).slice(0, 400)}`,
      );
    }
  }
const top = await all(a, "");
console.log(
  `${paths.length * 2 - failed}/${paths.length * 2} the same; ${top.length} on the top`,
);
process.exit(failed ? 1 : 0);
