import { dirname } from "node:path";
import { fileURLToPath } from "node:url";

import adapter from "@sveltejs/adapter-bun";
import { sveltekit } from "@sveltejs/kit/vite";
import type { BunPlugin, OnLoadArgs } from "bun";
import { defineConfig, type Plugin } from "vite";

const CLIP_WORKER = 'new URL("./clip.worker.ts", import.meta.url)';

/**
 * Builds clip.worker.ts as a server entry of its own, clip.worker.js, which
 * the executable embeds next to its own entry (below), so every chunk finds
 * it at ./clip.worker.js. Vite does this for the browser's workers only; left
 * alone, the URL names a .ts file the build does not have.
 */
function serverWorker(): Plugin {
  return {
    name: "lgtm:server-worker",
    apply: "build",
    applyToEnvironment: (env) => env.name === "ssr",
    transform(code, id) {
      if (!id.endsWith("/src/lib/server/groups/infer.ts")) return;
      if (!code.includes(CLIP_WORKER))
        this.error(`infer.ts no longer says ${CLIP_WORKER}`);
      this.emitFile({
        type: "chunk",
        id: fileURLToPath(
          new URL("src/lib/server/groups/clip.worker.ts", import.meta.url),
        ),
        fileName: "clip.worker.js",
      });
      // Within one line, so the lines still map without a new source map.
      return {
        code: code.replace(CLIP_WORKER, CLIP_WORKER.replace(".ts", ".js")),
        map: null,
      };
    },
  };
}

// Passed through to Bun.build, whose plugins the adapter's types leave out.
const plugins: BunPlugin[] = [
  {
    name: "lgtm:clip-worker-entry",
    setup({ config: { entrypoints } }) {
      entrypoints.push(`${dirname(entrypoints[0]!)}/clip.worker.js`);
    },
  },
  {
    // onnxruntime's native build (and the libonnxruntime beside it) cannot be
    // embedded, and the executable looks up no packages: its JS goes inside,
    // the binding is read from node_modules in the working directory, as model/ is.
    name: "lgtm:onnxruntime-binding",
    setup(build) {
      build.onLoad(
        { filter: /onnxruntime-node\/dist\/binding\.js$/ },
        async ({ path }: OnLoadArgs) => {
          const js = await Bun.file(path).text();
          const contents = js.replace(
            "require(`../bin/",
            "require(`${process.cwd()}/node_modules/onnxruntime-node/bin/",
          );
          if (contents === js)
            throw new Error(`${path} no longer says ../bin/`);
          return { loader: "js", contents };
        },
      );
    },
  },
];
const buildOptions = { compile: { trim: true }, plugins };

export default defineConfig(({ command }) => ({
  plugins: [
    serverWorker(),
    sveltekit({
      // One executable, build/server, with the client's files and the CLIP
      // worker inside and the Bun and Node APIs it does not use left out.
      adapter: adapter({ buildOptions }),
      // A compiler warning (a11y and the like) fails the build; dev only shows it.
      onwarn(warning, handler) {
        handler(warning);
        if (command === "build") process.exitCode = 1;
      },
      version: {
        // The commit, so every rollout has its own version.json.
        name: process.env.APP_VERSION || undefined,
        // Open tabs notice a deploy before a navigation fails.
        pollInterval: 60_000,
      },
    }),
  ],
  server: {
    host: true,
  },
  ssr: {
    external: ["bun:sqlite", "onnxruntime-node"],
  },
  optimizeDeps: {
    exclude: ["bun:sqlite"],
  },
}));
