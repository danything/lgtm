// writes.ts <a> <b> <webp>: the same writes, in the same order, to both servers
// (on copies of one database, so ids line up); answers and what they leave
// behind must match. File names the servers make up are compared by position.
const [a, b, picture] = process.argv.slice(2);
const webp = await Bun.file(picture).arrayBuffer();
const uuid =
  /[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\.webp/g;

type Step = {
  method?: string;
  path: string;
  json?: unknown;
  form?: () => FormData;
  cookie?: string | null;
  origin?: string;
};

// A Set-Cookie without its value, attributes in one case and order (ASP.NET writes them lower case).
const cookie = (c: string) => {
  const [pair, ...attrs] = c.split(";").map((p) => p.trim());
  return [
    pair.replace(/=.*/, "=…"),
    ...attrs.map((p) => p.toLowerCase()).sort(),
  ].join("; ");
};

async function send(base: string, s: Step, names: Map<string, string>) {
  const headers: Record<string, string> = {};
  if (s.cookie !== null) headers.cookie = s.cookie ?? "key=k1";
  // Both servers take themselves for https (adapter-bun without a protocol header).
  headers.origin = s.origin ?? base.replace("http://", "https://");
  let body: BodyInit | undefined;
  if (s.json !== undefined) {
    headers["content-type"] = "application/json";
    // A server's own made-up names, put back where the step says #0, #1...
    body = JSON.stringify(s.json).replace(
      /#(\d+)/g,
      (_, i) => [...names.keys()][Number(i)] ?? _,
    );
  } else if (s.form) body = s.form();
  const res = await fetch(base + s.path, {
    method: s.method ?? (body ? "POST" : "GET"),
    headers,
    body,
    redirect: "manual",
  });
  let text = await res.text();
  // Each made-up name becomes #n, in the order first seen.
  for (const m of text.match(uuid) ?? [])
    if (!names.has(m)) names.set(m, `#${names.size}`);
  text = text.replace(uuid, (m) => names.get(m)!);
  const type = res.headers.get("content-type")?.split(";")[0] ?? "";
  return {
    status: res.status,
    type,
    location: res.headers.get("location"),
    // .NET keeps a sign-in state cookie of its own (Bun used a fixed state).
    cookies: res.headers
      .getSetCookie()
      .filter((c) => !c.startsWith("state="))
      .map(cookie),
    body: text,
  };
}

const upload = (n: number, folderId?: string) => () => {
  const f = new FormData();
  for (let i = 0; i < n; i++)
    f.append("files", new File([webp], `p${i}.webp`, { type: "image/webp" }));
  if (folderId !== undefined) f.append("folderId", folderId);
  return f;
};

const steps: Step[] = [
  { path: "/lgtm/folders" },
  { path: "/lgtm/folders", cookie: null },
  { path: "/lgtm/folders", json: { name: "  たな  " } },
  { path: "/lgtm/folders", json: { name: "たな" } },
  { path: "/lgtm/folders", json: { name: "" } },
  { path: "/lgtm/folders", json: { name: "x".repeat(41) } },
  { path: "/lgtm/folders", json: { name: 3 } },
  { path: "/lgtm/folders", json: { name: "べつ" } },
  { method: "PATCH", path: "/lgtm/folders/1", json: { name: "名前" } },
  { method: "PATCH", path: "/lgtm/folders/1", json: { name: "べつ" } },
  { method: "PATCH", path: "/lgtm/folders/99", json: { name: "z" } },
  { method: "PATCH", path: "/lgtm/folders/abc", json: { name: "z" } },
  { path: "/lgtm/upload", form: upload(2, "1") },
  { path: "/lgtm/upload", form: upload(1) },
  { path: "/lgtm/upload", form: upload(1, "99") },
  { path: "/lgtm/upload", form: upload(0) },
  { path: "/lgtm/upload", form: upload(1), cookie: null },
  { path: "/lgtm/upload", form: upload(1), origin: "https://evil.example" },
  {
    path: "/lgtm/upload",
    form: () => {
      const f = new FormData();
      f.append("files", new File(["not a picture"], "x.webp"));
      return f;
    },
  },
  { path: "/lgtm/images?find=true" },
  { path: "/lgtm/images?find=true&folder=1" },
  { path: "/lgtm/images?find=true&folder=none" },
  { path: "/lgtm/folders" },
  { path: "/lgtm/move", json: { fileNames: ["#2"], folderId: 2 } },
  { path: "/lgtm/move", json: { fileNames: ["#0", "#1"], folderId: null } },
  { path: "/lgtm/move", json: { fileNames: [], folderId: null } },
  { path: "/lgtm/move", json: { fileNames: ["#0"] } },
  { path: "/lgtm/move", json: { fileNames: ["nope.webp"], folderId: null } },
  { path: "/lgtm/move", json: { fileNames: ["#0"], folderId: 99 } },
  { path: "/lgtm/move", json: { fileNames: ["#0"], folderId: 1.5 } },
  { path: "/lgtm/images?find=true&folder=2" },
  // No body is checked like a form.
  { method: "DELETE", path: "/lgtm/folders/2", origin: "https://evil.example" },
  { method: "DELETE", path: "/lgtm/folders/2" },
  { method: "DELETE", path: "/lgtm/folders/2" },
  { path: "/lgtm/images?find=true&folder=none" },
  { path: "/lgtm/delete", json: { fileName: "#1" } },
  { path: "/lgtm/delete", json: { fileName: "#1" } },
  { path: "/lgtm/delete", json: {} },
  { path: "/lgtm/delete", json: { fileName: "#0" }, cookie: "key=k2" },
  { path: "/lgtm/delete", json: { fileName: "#0" }, cookie: null },
  {
    path: "/lgtm/delete",
    json: { fileName: "#0" },
    origin: "https://evil.example",
  },
  { path: "/lgtm/images?find=true" },
  // k2 is "two", an admin by ADMIN_GH_LOGINS; k1 is not.
  { path: "/api/admin", json: { userKey: "k2", admin: true } },
  {
    path: "/api/admin",
    json: { userKey: "k1", admin: true },
    cookie: "key=k2",
  },
  {
    path: "/api/admin",
    json: { userKey: "k2", admin: false },
    cookie: "key=k2",
  },
  { path: "/api/admin", json: { userKey: "k1" }, cookie: "key=k2" },
  {
    path: "/api/admin",
    json: { userKey: "k1", admin: false },
    cookie: "key=k2",
  },
  {
    method: "DELETE",
    path: "/api/admin",
    json: { userKey: "k2" },
    cookie: "key=k2",
  },
  {
    method: "DELETE",
    path: "/api/admin",
    json: { userKey: "k1" },
    cookie: "key=k2",
  },
  { path: "/lgtm/images?find=true" },
  { path: "/lgtm/images" },
  { path: "/api/gh/oauth", cookie: null },
  { path: "/api/gh/cb?state=wrong&code=x", cookie: null },
  { path: "/api/gh/cb", cookie: null },
];

const names = { a: new Map<string, string>(), b: new Map<string, string>() };
let failed = 0;
for (const s of steps) {
  const x = await send(a, s, names.a);
  const y = await send(b, s, names.b);
  const label = `${s.method ?? (s.json !== undefined || s.form ? "POST" : "GET")} ${s.path} ${s.json ? JSON.stringify(s.json) : ""} ${s.cookie === undefined ? "" : `cookie=${s.cookie}`}${s.origin ? ` origin=${s.origin}` : ""}`;
  // The redirect to GitHub carries the server's own address.
  const loc = (r: typeof x, base: string) =>
    r.location
      ?.replaceAll(new URL(base).host, "HOST")
      .replaceAll(encodeURIComponent(new URL(base).host), "HOST")
      .replace(/state=[^&]*/, "state=…");
  if (
    JSON.stringify({ ...x, location: loc(x, a) }) !==
    JSON.stringify({ ...y, location: loc(y, b) })
  ) {
    failed++;
    console.log(
      `✗ ${label}\n  a ${JSON.stringify(x).slice(0, 500)}\n  b ${JSON.stringify(y).slice(0, 500)}`,
    );
  }
}
console.log(`writes: ${steps.length - failed}/${steps.length} the same`);
process.exit(failed ? 1 : 0);
