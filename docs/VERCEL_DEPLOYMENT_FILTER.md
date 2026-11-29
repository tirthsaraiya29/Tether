# Vercel deployment filtering

The `tether` Vercel project runs:

```sh
node scripts/vercel-ignore-build.cjs
```

The script compares the previous successful deployment commit with the incoming commit.

A deployment proceeds when one of these website inputs changes:

- `index.html`, `power.html`, or `dev.html`
- `vercel.json`
- `sitemap.xml` or `robots.txt`
- `manifest.webmanifest`
- Root favicon, app icon, and Apple touch icon files
- Anything under `docs/assets/`
- The ignore script itself

Changes elsewhere in the repository are skipped. The script fails open: if a commit SHA is unavailable, a shallow clone lacks the comparison commit, or Git reports an error, the deployment proceeds rather than risking a stale website.

Vercel's ignored-build-step exit codes are intentionally counterintuitive: exit code `0` skips the deployment; exit code `1` continues the build.
