# Browser codecs (wasm), the page's script (Bun), the server (.NET Native AOT)
# and the CLIP model, into one chiseled image.
#
#   docker build -t lgtm .
#   docker build --target test .     # the .NET tests, CLIP included

ARG SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:11.0.101-resolute-aot@sha256:547160aa4fcc8db1102b1e06d5765411a8b17ebc889db25da513428ad74b3bb7
ARG RUNTIME_IMAGE=mcr.microsoft.com/dotnet/runtime-deps:11.0.1-resolute-chiseled@sha256:35afbb04b2c3bef1648e794eec329de7124c1bc492fcfd3e600dbd704e5e8f90

# The browser's codecs: wasm/lgtm.cpp over libwebp and giflib, and wasm/heif.cpp
# over libheif. libwebp's CMake under Emscripten finds SSE4.1 but not the SSE2 it
# needs, so both are forced on (wasm SIMD). Sources are pinned.
FROM emscripten/emsdk:7.0.5 AS wasm
WORKDIR /tmp
ENV FLAGS="-O3 -msimd128 -msse2 -msse4.1"
# Libraries before wasm/ is copied, so an edit there only re-links.
# libwebp v1.6.0.
RUN git clone -q https://github.com/webmproject/libwebp.git libwebp \
	&& git -C libwebp checkout -q 4fa21912338357f89e4fd51cf2368325b59e9bd9 \
	&& emcmake cmake -S libwebp -B libwebp/build \
		-DCMAKE_BUILD_TYPE=Release \
		-DCMAKE_C_FLAGS="$FLAGS -DWEBP_HAVE_SSE2 -DWEBP_HAVE_SSE41" \
		-DCMAKE_DISABLE_FIND_PACKAGE_Threads=1 \
		-DWEBP_ENABLE_SIMD=ON \
		-DWEBP_BUILD_CWEBP=OFF -DWEBP_BUILD_DWEBP=OFF \
		-DWEBP_BUILD_GIF2WEBP=OFF -DWEBP_BUILD_IMG2WEBP=OFF \
		-DWEBP_BUILD_VWEBP=OFF -DWEBP_BUILD_EXTRAS=OFF \
		-DWEBP_BUILD_WEBPINFO=OFF -DWEBP_BUILD_ANIM_UTILS=OFF >/dev/null \
	&& make -s -C libwebp/build -j"$(nproc)" webp sharpyuv webpmux webpdemux >/dev/null
# giflib 6.1.3, only its decoding half.
RUN git clone -q https://git.code.sf.net/p/giflib/code giflib \
	&& git -C giflib checkout -q edff4aed17f857442ab0cac31566572ba08f93d3 \
	&& for f in dgif_lib gifalloc gif_err gif_hash openbsd-reallocarray; do \
		emcc -c $FLAGS -I giflib -o giflib/$f.o giflib/$f.c || exit 1; \
	done
# libde265 v1.1.3 and libheif v1.23.7 for HEIC. libde265 only takes its SSE
# paths on x86, so under wasm it is plain C; one still decodes fast enough.
RUN git clone -q https://github.com/strukturag/libde265.git libde265 \
	&& git -C libde265 checkout -q ba62bf4cfb3242f3bf0a45617ff09e35236e4d82 \
	&& emcmake cmake -S libde265 -B libde265/build \
		-DCMAKE_BUILD_TYPE=Release \
		-DCMAKE_C_FLAGS="-O3 -msimd128" -DCMAKE_CXX_FLAGS="-O3 -msimd128" \
		-DCMAKE_INSTALL_PREFIX=/tmp/prefix -DBUILD_SHARED_LIBS=OFF \
		-DENABLE_SDL=OFF -DENABLE_DECODER=OFF -DENABLE_ENCODER=OFF >/dev/null \
	&& make -s -C libde265/build -j"$(nproc)" install >/dev/null
RUN git clone -q https://github.com/strukturag/libheif.git libheif \
	&& git -C libheif checkout -q 12a259a5882dd99d45ec5fc77e296a3b620d1e2e \
	&& emcmake cmake -S libheif -B libheif/build \
		-DCMAKE_BUILD_TYPE=Release \
		-DCMAKE_C_FLAGS="-O3 -msimd128" -DCMAKE_CXX_FLAGS="-O3 -msimd128" \
		-DBUILD_SHARED_LIBS=OFF -DBUILD_TESTING=OFF -DWITH_EXAMPLES=OFF \
		-DWITH_GDK_PIXBUF=OFF -DENABLE_PLUGIN_LOADING=OFF \
		-DENABLE_MULTITHREADING_SUPPORT=OFF -DWITH_LIBSHARPYUV=OFF \
		-DWITH_LIBDE265=ON -DLIBDE265_INCLUDE_DIR=/tmp/prefix/include \
		-DLIBDE265_LIBRARY=/tmp/prefix/lib/libde265.a \
		-DWITH_X265=OFF -DWITH_X264=OFF -DWITH_OpenH264_DECODER=OFF \
		-DWITH_AOM_DECODER=OFF -DWITH_AOM_ENCODER=OFF -DWITH_DAV1D=OFF >/dev/null \
	&& make -s -C libheif/build -j"$(nproc)" heif >/dev/null
COPY wasm/ /src/
# @ts-nocheck (put first by --extern-pre-js) keeps the type check out; the types
# are the hand-written .d.ts. HEIF is its own module so only HEIC uploads
# download it.
RUN mkdir /out \
	&& COMMON="-lembind -s EXPORT_ES6=1 -s MODULARIZE=1 -s ALLOW_MEMORY_GROWTH=1 --extern-pre-js /src/ts-nocheck.txt" \
	&& WORKER="$COMMON -s ENVIRONMENT=worker -s MAXIMUM_MEMORY=4GB" \
	&& WEBP="-I libwebp/src -I giflib /src/lgtm.cpp giflib/*.o \
		libwebp/build/libwebp.a libwebp/build/libsharpyuv.a \
		libwebp/build/libwebpmux.a libwebp/build/libwebpdemux.a" \
	&& em++ $FLAGS -std=c++17 $WORKER -o /out/lgtm-wasm.js $WEBP \
	&& em++ -O3 -msimd128 -std=c++20 $WORKER \
		-I libheif/libheif/api -I libheif/build/libheif -I libheif/build \
		-o /out/heif-wasm.js \
		/src/heif.cpp libheif/build/libheif/libheif.a /tmp/prefix/lib/libde265.a

# Only the wasm and its loaders, for `--target wasm-out --output ...` (scripts/build-wasm.sh).
FROM scratch AS wasm-out
COPY --from=wasm /out/ /

# The page's script and styles: checked (lint, format, types, unit tests),
# then bundled and minified. Bun is only here, not in the image.
FROM oven/bun:1.5.0-slim AS client
WORKDIR /src
COPY package.json bun.lock ./
RUN bun i --frozen-lockfile
COPY tsconfig.json bunfig.toml ./
COPY client/ client/
COPY src/Lgtm/Groups/lgtm.webp src/Lgtm/Groups/
# Checked before the generated wasm loaders are beside it (they have .d.ts).
RUN bun run lint && bun run check && bun run test
COPY --from=wasm-out / client/lgtm/vendor/
RUN bun run build
# Moving between pages: htmx with its head-merging and preloading extensions, as one file
# renovate: datasource=npm depName=htmx.org
ARG HTMX_VERSION=4.0.2
ADD https://registry.npmjs.org/htmx.org/-/htmx.org-${HTMX_VERSION}.tgz /tmp/htmx.tgz
RUN mkdir /tmp/htmx && tar xzf /tmp/htmx.tgz -C /tmp/htmx && cd /tmp/htmx/package/dist \
	&& awk 1 htmx.min.js ext/hx-head.min.js ext/hx-preload.min.js > /src/build/client/htmx.js

# The image tower of CLIP ViT-B/32 (8-bit); the revision is the one in Groups/Clip.cs.
FROM scratch AS model
ADD --checksum=sha256:583fd1110a514667812fee7d684952aaf82a99b959760c8d7dca7e0ab9839299 \
	https://huggingface.co/Xenova/clip-vit-base-patch32/resolve/6b7c523703ae26e39be4b03774966f8571c7f523/onnx/vision_model_quantized.onnx \
	/vision.onnx

# libwebp v1.6.0, as in the wasm stage, for reading stored WebPs on the server:
# libwebp.a goes into the executable, libwebp.so is for the tests. Its SSE4.1
# and AVX2 code is picked at run time, as its CMake build does.
FROM ${SDK_IMAGE} AS libwebp
WORKDIR /tmp
RUN git clone -q https://github.com/webmproject/libwebp.git w \
	&& git -C w checkout -q 4fa21912338357f89e4fd51cf2368325b59e9bd9 \
	&& cd w && mkdir /o /libwebp && for f in src/dec/*.c src/demux/*.c src/dsp/*.c src/utils/*.c sharpyuv/*.c; do \
		case "$f" in *_sse41.c) x=-msse4.1 ;; *_avx2.c) x=-mavx2 ;; *) x= ;; esac; \
		gcc -c -O2 -fPIC -DWEBP_HAVE_SSE41 -DWEBP_HAVE_AVX2 $x -I. -o "/o/$(echo "$f" | tr / _).o" "$f" || exit 1; \
	done \
	&& ar rcs /libwebp/libwebp.a /o/*.o && gcc -shared -o /libwebp/libwebp.so /o/*.o -lm \
	&& cp COPYING PATENTS /libwebp/

FROM ${SDK_IMAGE} AS test
COPY --from=libwebp /libwebp/libwebp.so /usr/local/lib/
COPY --from=model /vision.onnx /model/vision.onnx
ENV LD_LIBRARY_PATH=/usr/local/lib MODEL_DIR=/model ORT_DISABLE_TELEMETRY=1
WORKDIR /src
COPY global.json Directory.Build.props ./
COPY src/Lgtm/Lgtm.csproj src/Lgtm/
COPY tests/Lgtm.Tests/Lgtm.Tests.csproj tests/Lgtm.Tests/
RUN dotnet restore tests/Lgtm.Tests
COPY src/ src/
COPY tests/ tests/
RUN dotnet run --project tests/Lgtm.Tests

# AOT builds for the CPU it runs on; onnxruntime's and libwebp's builds here are x64.
FROM ${SDK_IMAGE} AS build
ARG TARGETARCH
RUN [ "${TARGETARCH:-amd64}" = amd64 ] || { echo "x64 only: $TARGETARCH" >&2; exit 1; }
WORKDIR /src
COPY global.json Directory.Build.props ./
COPY src/Lgtm/Lgtm.csproj src/Lgtm/
RUN dotnet restore src/Lgtm/Lgtm.csproj -r linux-x64
COPY --from=libwebp /libwebp /libwebp
COPY src/ src/
RUN dotnet publish src/Lgtm/Lgtm.csproj -c Release --no-restore -r linux-x64 \
		-p:WebPLib=/libwebp/libwebp.a -p:CopyOutputSymbolsToPublishDirectory=false -o /publish \
	&& mkdir -p /out/app /out/runtime /out/data /out/images \
	&& cp /publish/Lgtm /out/app/ && cp /publish/libonnxruntime.so /publish/libe_sqlite3.so /out/runtime/
# Licenses of what the executable and the runtime libraries hold (licenses/<name>/):
# .NET's, each NuGet package's nuspec and bundled texts, libwebp's.
RUN mkdir -p /out/licenses/dotnet/runtime /out/licenses/libwebp \
	&& cp /usr/share/dotnet/LICENSE.txt /usr/share/dotnet/ThirdPartyNotices.txt /out/licenses/dotnet/runtime/ \
	&& cp /libwebp/COPYING /libwebp/PATENTS /out/licenses/libwebp/ \
	&& cd /root/.nuget/packages && for d in */*/; do \
		p="/out/licenses/dotnet/${d%%/*}" && mkdir -p "$p" && cp "$d"*.nuspec "$p/" \
		&& find "$d" -maxdepth 1 -type f \( -iname 'license*' -o -iname '*notice*' \) -exec cp -t "$p/" {} + || exit 1; \
	done
ADD --chmod=644 --checksum=sha256:cfc7749b96f63bd31c3c42b5c471bf756814053e847c10f3eb003417bc523d30 https://raw.githubusercontent.com/ericsink/SQLitePCL.raw/v3.0.5/LICENSE.TXT /out/licenses/dotnet/sqlitepclraw/
ADD --chmod=644 --checksum=sha256:5a1ab2f670f86dd2f8d42e40a8459cc278ca6d5225a7e2a5fa3ea0184396a6d9 https://raw.githubusercontent.com/ericsink/SQLitePCL.raw/v3.0.5/NOTICE.TXT /out/licenses/dotnet/sqlitepclraw/

# chiseled: no shell or package manager, but the glibc and libstdc++ onnxruntime
# links. 1000:1000 is the Bun image's user, which owns the PVCs.
FROM ${RUNTIME_IMAGE}
WORKDIR /usr/src/app
EXPOSE 3000
# PORT decides; the base image's ASPNETCORE_HTTP_PORTS would warn at every start.
ENV ORT_DISABLE_TELEMETRY=1 ASPNETCORE_HTTP_PORTS= BODY_SIZE_LIMIT=100M
# The layers that rarely change go first, so a release only adds the last ones.
COPY --from=model --chown=1000:1000 /vision.onnx ./model/vision.onnx
COPY --from=build /out/runtime/ ./
COPY --from=build --chown=1000:1000 /out/data ./data
COPY --from=build --chown=1000:1000 /out/images ./images
COPY --from=build /out/licenses ./licenses
COPY static/ ./static/
COPY LICENSE ./licenses/lgtm/
ARG APP_VERSION
ENV APP_VERSION=$APP_VERSION
COPY --from=client /src/build/client/ ./client/
COPY --from=build /out/app/ ./
USER 1000:1000
ENTRYPOINT ["./Lgtm"]
