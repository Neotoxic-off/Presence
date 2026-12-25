# One image: the .NET backend on 127.0.0.1:1011 (never published) and the
# Next.js frontend on 0.0.0.0:1010, started by docker-entrypoint.sh.

# The publish output is portable IL, so it builds natively even for an arm64
# image: the .NET SDK is unreliable under QEMU emulation.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0@sha256:aff8e56307cc2389d1b07d60a2d9512402361d445be6e24630e1edf89ae50bcd AS backend-build
WORKDIR /src
COPY backend/Presence.csproj backend/packages.lock.json ./
RUN dotnet restore --locked-mode
COPY backend/ .
# The version the app shows: CI passes the VERSION file on master, "dev" elsewhere.
# Not named VERSION: MSBuild reads environment variables as properties, case-insensitively,
# so a VERSION variable would become $(Version) and "dev" is not a valid one.
ARG PRESENCE_VERSION=dev
RUN dotnet publish -c Release -o /out --no-restore -p:InformationalVersion="$PRESENCE_VERSION"

FROM node:26-alpine@sha256:5f34ae846dc28d3666d2929d94301a3cf79ca946c36f467525ee869dfb171e33 AS frontend-build
WORKDIR /app
ENV NEXT_TELEMETRY_DISABLED=1
COPY frontend/package.json frontend/package-lock.json ./
RUN npm ci
COPY frontend/ .
RUN npm run build

# Alpine like the node stage, so the copied musl node binary runs as is.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-alpine@sha256:9dd98219c969bce690111b002347724bbcb903c4604ec3bd09b452ed640b816a
WORKDIR /app
ENV NODE_ENV=production
ENV NEXT_TELEMETRY_DISABLED=1

COPY --from=frontend-build /usr/local/bin/node /usr/local/bin/node
COPY --from=backend-build /out ./backend
# The app user owns the frontend: Next.js writes its image cache under .next/cache.
COPY --from=frontend-build --chown=app:app /app/.next/standalone ./frontend
COPY --from=frontend-build /app/.next/static ./frontend/.next/static
# The standalone server serves public/ only when it is copied next to it: service worker and app icons.
COPY --from=frontend-build /app/public ./frontend/public
COPY --from=frontend-build /app/lib/socket-address.ts ./frontend/socket-address.ts
COPY --chmod=755 docker-entrypoint.sh /usr/local/bin/docker-entrypoint.sh

EXPOSE 1010
VOLUME /data

# Through the frontend's proxy to the backend: a hung backend turns the container unhealthy.
HEALTHCHECK --interval=30s --timeout=5s --start-period=30s --retries=3 \
    CMD wget -q --spider http://127.0.0.1:1010/api/health || exit 1

ENTRYPOINT ["/usr/local/bin/docker-entrypoint.sh"]
