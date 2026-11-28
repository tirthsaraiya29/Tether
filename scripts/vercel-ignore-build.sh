
#!/bin/sh

if [ -z "$VERCEL_GIT_PREVIOUS_SHA" ]; then
  exit 1
fi

git diff --quiet "$VERCEL_GIT_PREVIOUS_SHA" "$VERCEL_GIT_COMMIT_SHA" -- \
  index.html power.html dev.html vercel.json sitemap.xml robots.txt \
  manifest.webmanifest favicon.svg favicon.ico \
  apple-touch-icon.png icon-192.png icon-512.png docs/assets/
