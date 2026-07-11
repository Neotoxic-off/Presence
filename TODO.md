# TODO

- [x] Fix `ECONNREFUSED` proxy — rewrites were baked at build time in standalone
      output, so `BACKEND_URL` was ignored. Replaced with a runtime proxy route
      (`frontend/app/api/[...path]/route.ts`).
- [x] Ports changed: frontend **1010**, backend **1011** (Dockerfiles,
      docker-compose, `npm run dev`).
- [x] UI redesign — Epic launcher style: dark, épuré, pale pink accent.
- [x] Game search by name (Steam store search) instead of raw app id.
