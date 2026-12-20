# The .NET (Native AOT) server, side by side with the Bun one (../Dockerfile)
# until it takes over. The context is the repository's top: it reads the model
# stage's URL, the groups' JSON and the mark from there.
#
#   docker build -f dotnet/Dockerfile -t lgtm-dotnet .
#   docker build -f dotnet/Dockerfile --target test .

ARG SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:11.0.101-resolute-aot@sha256:dcff5b9a2df3503e29e1c906b9ae75644083efc2d4ee723070320a59c7d153f9
ARG RUNTIME_IMAGE=mcr.microsoft.com/dotnet/runtime-deps:11.0.1-resolute-chiseled@sha256:35afbb04b2c3bef1648e794eec329de7124c1bc492fcfd3e600dbd704e5e8f90

# The image tower of CLIP ViT-B/32 (8-bit); the revision is the one in Groups/Clip.cs.
FROM scratch AS model
ADD --checksum=sha256:583fd1110a514667812fee7d684952aaf82a99b959760c8d7dca7e0ab9839299 \
	https://huggingface.co/Xenova/clip-vit-base-patch32/resolve/6b7c523703ae26e39be4b03774966f8571c7f523/onnx/vision_model_quantized.onnx \
	/vision.onnx

# libwebp v1.6.0, the browser's own (../Dockerfile), for reading stored WebPs:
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
COPY dotnet/global.json dotnet/Directory.Build.props dotnet/
COPY dotnet/src/Lgtm/Lgtm.csproj dotnet/src/Lgtm/
COPY dotnet/tests/Lgtm.Tests/Lgtm.Tests.csproj dotnet/tests/Lgtm.Tests/
RUN dotnet restore dotnet/tests/Lgtm.Tests
COPY src/lib/server/groups/*.json src/lib/server/groups/
COPY src/lib/assets/lgtm.webp src/lib/assets/
COPY tests/fixtures/ tests/fixtures/
COPY dotnet/ dotnet/
RUN dotnet run --project dotnet/tests/Lgtm.Tests

# AOT builds for the CPU it runs on; onnxruntime's and libwebp's builds here are x64.
FROM ${SDK_IMAGE} AS build
ARG TARGETARCH
RUN [ "${TARGETARCH:-amd64}" = amd64 ] || { echo "x64 only: $TARGETARCH" >&2; exit 1; }
WORKDIR /src
COPY dotnet/global.json dotnet/Directory.Build.props dotnet/
COPY dotnet/src/Lgtm/Lgtm.csproj dotnet/src/Lgtm/
RUN dotnet restore dotnet/src/Lgtm/Lgtm.csproj -r linux-x64
COPY --from=libwebp /libwebp /libwebp
COPY src/lib/server/groups/*.json src/lib/server/groups/
COPY src/lib/assets/lgtm.webp src/lib/assets/
COPY dotnet/src/ dotnet/src/
RUN dotnet publish dotnet/src/Lgtm/Lgtm.csproj -c Release --no-restore -r linux-x64 \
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
COPY LICENSE ./licenses/lgtm/
ARG APP_VERSION
ENV APP_VERSION=$APP_VERSION
COPY --from=build /out/app/ ./
USER 1000:1000
ENTRYPOINT ["./Lgtm"]
