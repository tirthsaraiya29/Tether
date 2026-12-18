#!/usr/bin/env node
'use strict';

// Vercel Ignored Build Step:
//   exit 0 = skip deployment
//   exit 1 = continue deployment
//
// Fail open: missing refs, shallow-clone gaps, or git errors must build.

const { spawnSync } = require('node:child_process');

const base = process.env.VERCEL_GIT_PREVIOUS_SHA;
const head = process.env.VERCEL_GIT_COMMIT_SHA;

const websitePaths = [
  'index.html',
  'power.html',
  'dev.html',
  'vercel.json',
  'sitemap.xml',
  'robots.txt',
  'manifest.webmanifest',
  'favicon.svg',
  'favicon.ico',
  'apple-touch-icon.png',
  'icon-192.png',
  'icon-512.png',
  'docs/assets/',
  'scripts/vercel-ignore-build.cjs',
  'api/',
  'middleware.ts',
];

function git(args) {
  return spawnSync('git', args, {
    cwd: process.cwd(),
    encoding: 'utf8',
    stdio: 'ignore',
  });
}

if (!base || !head) {
  console.log('Missing previous/current commit SHA; proceeding with deployment.');
  process.exit(1);
}

for (const sha of [base, head]) {
  const check = git(['cat-file', '-e', `${sha}^{commit}`]);
  if (check.status !== 0) {
    console.log('A comparison commit is unavailable; proceeding with deployment.');
    process.exit(1);
  }
}

const diff = git(['diff', '--quiet', base, head, '--', ...websitePaths]);

if (diff.status === 0) {
  console.log('No website files changed; skipping deployment.');
  process.exit(0);
}

if (diff.status === 1) {
  console.log('Website files changed; proceeding with deployment.');
  process.exit(1);
}

console.log('Git diff failed; proceeding with deployment.');
process.exit(1);
