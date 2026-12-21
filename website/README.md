# Modulus documentation site

[Docusaurus](https://docusaurus.io/) site for the Modulus framework. Needs Node.js 20 or newer.

```bash
npm ci            # install exactly what the lockfile says
npm start         # dev server on http://localhost:3001
npm run typecheck
npm run build     # static site in build/; fails on broken links and anchors
npm run serve     # serve the built site
```

The site is static: upload `build/` to any static host. It defaults to `https://modulus.dev` at the root path.
For another address, set `SITE_URL` and `BASE_URL` at build time:

```bash
SITE_URL=https://modulus-framework.github.io BASE_URL=/modulus/ npm run build
```

The search box works only on a built site (`npm run build && npm run serve`), not on the dev server.

CI (`.github/workflows/website.yml`) type-checks and builds every change under `website/`. It does not deploy.

The social card is `static/img/social-card.png`, rendered from `social-card.svg` at 1200×630; render it again after editing the SVG.
