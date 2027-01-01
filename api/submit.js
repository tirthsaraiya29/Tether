// Tether website submission endpoint (Vercel serverless).
// Creates public GitHub issues for bug/feature/appreciation submissions and
// stores contact details privately. Security reports never become public issues.
//
// Required environment variables (set in Vercel project settings, never committed):
//   GITHUB_TOKEN        — fine-grained token with "Issues: Read & write" on Tether
//   PRIVATE_REPO_TOKEN  — (optional) token with repo scope on the private contacts repo;
//                         falls back to GITHUB_TOKEN if unset
//   CONTACTS_REPO       — (optional) private repo for contact storage,
//                         default "tirthsaraiya29/tether-submissions" (must be private)

const REPO = 'tirthsaraiya29/Tether';
const API = 'https://api.github.com';

const MAX_FIELD = 10000;
const MAX_BODY = 200000;

const LABELS = {
  bug: { title: 'Bug', label: 'bug' },
  feature: { title: 'Feature', label: 'enhancement' },
  appreciation: { title: 'Appreciation', label: 'appreciation' }
};

// Simple per-IP rate limiter (per serverless instance; Vercel also fronts this).
const rateMap = new Map();
const RATE_LIMIT = 5;
const RATE_WINDOW_MS = 10 * 60 * 1000;
const RATE_MAP_PRUNE_AT = 500;
const RATE_MAP_MAX = 10000;
const verifiedPrivateRepos = new Set();

function json(res, status, obj) {
  res.statusCode = status;
  res.setHeader('Content-Type', 'application/json');
  res.end(JSON.stringify(obj));
}

function cleanStr(v, max = MAX_FIELD) {
  if (typeof v !== 'string') return '';
  // strip control chars except \n\r\t
  return v.replace(/[\u0000-\u0008\u000B\u000C\u000E-\u001F\u007F]/g, '').trim().slice(0, max);
}

function mdEsc(s) {
  // Prevent Markdown/HTML injection into issue bodies: no leading headers/links forgery.
  return String(s == null ? '' : s)
    .replace(/^#/gm, '#​')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/\[/g, '\\[')
    .replace(/\]/g, '\\]')
    .replace(/\]\(/g, '\\]\\(')
    .replace(/[`*_~|]/g, '\\$&');
}

function getClientIp(req) {
  const xff = req.headers && req.headers['x-forwarded-for'];
  if (typeof xff === 'string') {
    // Vercel appends the real client IP on the right.
    const last = xff.split(',').map(s => s.trim()).filter(Boolean).pop();
    if (last) return last;
  }
  return (req.socket && req.socket.remoteAddress) || 'unknown';
}

function checkRate(ip) {
  const now = Date.now();
  if (rateMap.size > RATE_MAP_PRUNE_AT) {
    for (const [k, v] of rateMap) {
      if (now - v.start > RATE_WINDOW_MS) rateMap.delete(k);
    }
  }
  const rec = rateMap.get(ip);
  if (!rec || now - rec.start > RATE_WINDOW_MS) {
    if (rateMap.size >= RATE_MAP_MAX) {
      for (const [k, v] of rateMap) {
        if (now - v.start > RATE_WINDOW_MS) rateMap.delete(k);
      }
      while (rateMap.size >= RATE_MAP_MAX) {
        const oldest = rateMap.keys().next().value;
        if (oldest === undefined) break;
        rateMap.delete(oldest);
      }
    }
    rateMap.set(ip, { start: now, n: 1 });
    return { ok: true };
  }
  rec.n += 1;
  if (rec.n > RATE_LIMIT) {
    return { ok: false, retry: Math.ceil((RATE_WINDOW_MS - (now - rec.start)) / 1000) };
  }
  return { ok: true };
}

function ghHeaders(token) {
  return {
    'Authorization': `Bearer ${token}`,
    'Accept': 'application/vnd.github+json',
    'User-Agent': 'tether-website'
  };
}

function buildBody(category, f, credit) {
  const creditLine = credit ? '<sub>Reported by [@' + credit + '](https://github.com/' + credit + ').</sub>\n' : '';
  const lines = [];
  if (category === 'bug') {
    lines.push('### Affected component', f.component ? mdEsc(f.component) : '_not provided_', '');
    lines.push('### Describe the bug', mdEsc(f.description), '');
    lines.push('### Steps to reproduce', mdEsc(f.reproduce), '');
    lines.push('### Expected behaviour', mdEsc(f.expected), '');
    lines.push('### Actual behaviour', mdEsc(f.actual), '');
    lines.push('### Tether version or commit', f.version ? mdEsc(f.version) : '_not provided_', '');
    lines.push('### Android environment', f.androidEnv ? mdEsc(f.androidEnv) : '_not provided_', '');
    lines.push('### Windows environment', f.windowsEnv ? mdEsc(f.windowsEnv) : '_not provided_', '');
    lines.push('### Logs and screenshots', f.logs ? mdEsc(f.logs) : '_not provided_', '');
    lines.push('### Additional context', f.additional ? mdEsc(f.additional) : '_not provided_', '');
    if (creditLine) lines.push(creditLine);
    lines.push('_Submitted via the Tether website Ask a Question form._');
  } else if (category === 'feature') {
    lines.push('### Problem or use case', mdEsc(f.problem), '');
    lines.push('### Proposed solution', mdEsc(f.solution), '');
    lines.push('### Relevant component', f.component ? mdEsc(f.component) : '_not provided_', '');
    lines.push('### Alternatives considered', f.alternatives ? mdEsc(f.alternatives) : '_not provided_', '');
    lines.push('### Additional context', f.context ? mdEsc(f.context) : '_not provided_', '');
    if (creditLine) lines.push(creditLine);
    lines.push('_Submitted via the Tether website Ask a Question form._');
  } else {
    lines.push('### Your message', mdEsc(f.message), '');
    lines.push('### Suggestions or feedback', f.feedback ? mdEsc(f.feedback) : '_not provided_', '');
    lines.push('### Acknowledgements', f.ack ? '- [x] No passwords, private keys, tokens, or other sensitive information included.' : '- [ ] (missing)', '');
    if (creditLine) lines.push(creditLine);
    lines.push('_Submitted via the Tether website Ask a Question form._');
  }
  return lines.join('\n').slice(0, MAX_BODY);
}

async function ensurePrivateRepo(contactsRepo, token) {
  if (verifiedPrivateRepos.has(contactsRepo)) return;
  const res = await fetch(`${API}/repos/${contactsRepo}`, {
    method: 'GET',
    headers: ghHeaders(token)
  });
  if (!res.ok) {
    throw new Error(`private repo check failed: ${res.status}`);
  }
  const repo = await res.json();
  if (repo?.private !== true) {
    throw new Error(`contacts repo is not private: ${contactsRepo}`);
  }
  verifiedPrivateRepos.add(contactsRepo);
}

async function putPrivateFile(path, message, contentB64, token, contactsRepo, label) {
  await ensurePrivateRepo(contactsRepo, token);
  const url = `${API}/repos/${contactsRepo}/contents/${path}`;
  const headers = { ...ghHeaders(token), 'Content-Type': 'application/json' };
  // secret-ish files; not a real secret but keep it out of diffs by default branch visibility
  let res = await fetch(url, {
    method: 'PUT',
    headers,
    body: JSON.stringify({ message, content: contentB64, branch: 'contacts' })
  });
  if (res.status === 404 || res.status === 409) {
    res = await fetch(url, {
      method: 'PUT',
      headers,
      body: JSON.stringify({ message, content: contentB64 })
    });
  }
  if (!res.ok && res.status !== 422) { // 422 = already exists, fine
    throw new Error(`${label} failed: ${res.status}`);
  }
}

// Contact details go ONLY here — a private repo owned by the maintainer.
async function storeContact(ref, email, phone, github, githubPublic, token, contactsRepo) {
  const content = Buffer.from(
    JSON.stringify({
      ref, email: email || null, phone: phone || null,
      github: github || null, github_public: !!githubPublic,
      at: new Date().toISOString()
    }, null, 2)
  ).toString('base64');
  await putPrivateFile(`${ref}.json`, `Contact info for submission ${ref}`, content, token, contactsRepo, 'contact store');
}

module.exports = async (req, res) => {
  if (req.method !== 'POST') {
    return json(res, 405, { ok: false, error: 'Method not allowed' });
  }

  const token = process.env.GITHUB_TOKEN;
  if (!token) {
    return json(res, 503, { ok: false, error: 'Submission service is not configured yet. Please report issues on GitHub directly.' });
  }

  const ip = getClientIp(req);
  const rate = checkRate(ip);
  if (!rate.ok) {
    return json(res, 429, { ok: false, error: 'Too many submissions. Please wait before trying again.', retry_after: rate.retry });
  }

  let body;
  try {
    const raw = await new Promise((resolve, reject) => {
      let data = '';
      req.on('data', c => {
        data += c;
        if (data.length > MAX_BODY) { reject(new Error('too large')); req.destroy(); }
      });
      req.on('end', () => resolve(data));
      req.on('error', reject);
    });
    body = JSON.parse(raw);
  } catch (e) {
    return json(res, 400, { ok: false, error: 'Invalid request.' });
  }

  const category = cleanStr(body.category, 20);
  const honeypot = cleanStr(body.website, 100);
  if (honeypot) return json(res, 200, { ok: true }); // bot: pretend success, do nothing
  if (body._ts !== undefined) {
    const ts = Number(body._ts);
    if (!Number.isFinite(ts) || Date.now() - ts < 3000 || Date.now() - ts > 24 * 60 * 60 * 1000) {
      return json(res, 400, { ok: false, error: 'Submission rejected.' }); // too-fast/invalid: likely bot
    }
  }

  const fields = body.fields && typeof body.fields === 'object' ? body.fields : {};
  const f = {};
  for (const k of Object.keys(fields)) {
    const key = cleanStr(k, 40);
    if (key === 'ack') {
      f.ack = fields[k] === true;
    } else {
      f[key] = cleanStr(fields[k]);
    }
  }

  const email = cleanStr(body.contact_email, 200);
  const phone = cleanStr(body.contact_phone, 30);
  const github = cleanStr(body.contact_github, 40);
  const githubPublic = github && body.contact_github_public === true;
  if (!email && !phone) {
    return json(res, 400, { ok: false, error: 'Contact information (email or phone) is required.' });
  }
  if (github && !/^[a-zA-Z\d](?:[a-zA-Z\d]|-(?=[a-zA-Z\d])){0,38}$/.test(github)) {
    return json(res, 400, { ok: false, error: 'Invalid GitHub username format.' });
  }

  const ref = `sub-${Date.now().toString(36)}-${require('crypto').randomBytes(4).toString('hex')}`;
  const contactsRepo = process.env.CONTACTS_REPO || 'tirthsaraiya29/tether-submissions';

  try {
    // ---- Security vulnerabilities: private only, never a public issue ----
    if (category === 'security') {
      if (f.ack !== true) {
        return json(res, 400, { ok: false, error: 'You must acknowledge confidential handling.' });
      }
      await storeContact(ref, email, phone, github, false, process.env.PRIVATE_REPO_TOKEN || token, contactsRepo);
      const detail = [
        `Ref: ${ref}`,
        `Affected component: ${f.component ? mdEsc(f.component) : 'unspecified'}`,
        `Reproducible: ${f.reproducible ? mdEsc(f.reproducible) : 'unspecified'}`,
        `Previously disclosed: ${f.disclosed ? mdEsc(f.disclosed) : 'unspecified'}`,
        '',
        '### Description',
        mdEsc(f.description || 'not provided'),
        '',
        '### Impact',
        mdEsc(f.impact || 'not provided'),
        '',
        '### Reproduction / evidence',
        mdEsc(f.reproduce || 'not provided')
      ].join('\n');
      // Persist the report itself in the private repo (never in Tether's public issues).
      const reportB64 = Buffer.from(detail).toString('base64');
      await putPrivateFile(
        `${ref}-report.md`,
        `Security report ${ref}`,
        reportB64,
        process.env.PRIVATE_REPO_TOKEN || token,
        contactsRepo,
        'security report store'
      );
      // Optional: also create a draft private advisory via the repo security-advisories API.
      // GitHub's REST API for repository security advisories requires Enterprise Cloud; if unavailable,
      // the private repo copy above is the handoff. The maintainer can promote it at:
      // https://github.com/tirthsaraiya29/Tether/security/advisories/new
      return json(res, 200, { ok: true, reference: ref });
    }

    // ---- Public categories: create a GitHub issue ----
    const tpl = LABELS[category];
    if (!tpl) return json(res, 400, { ok: false, error: 'Unknown submission category.' });

    const titleGuess = f.description || f.problem || f.message || '';
    const title = `[${tpl.title}]: ${mdEsc(titleGuess.split('\n')[0]).slice(0, 80) || ref}`;
    const issueBody = buildBody(category, f, githubPublic ? github : null);

    const created = await fetch(`${API}/repos/${REPO}/issues`, {
      method: 'POST',
      headers: { ...ghHeaders(token), 'Content-Type': 'application/json' },
      body: JSON.stringify({ title, body: issueBody, labels: [tpl.label] })
    });
    if (!created.ok) {
      const errText = await created.text();
      console.error(`issue creation failed: ${created.status} ${errText.slice(0, 300)}`);
      return json(res, 502, { ok: false, error: 'Could not create the issue on GitHub. Please try again shortly.' });
    }
    const issue = await created.json();

    // Store contact details privately, associated with the issue number.
    try {
      await storeContact(`issue-${issue.number}`, email, phone, github, githubPublic, process.env.PRIVATE_REPO_TOKEN || token, contactsRepo);
    } catch (e) {
      console.error(`contact storage failed for issue ${issue.number}: ${e.message}`);
      // Issue exists; contact association failed. Report success but note it for the maintainer.
      try {
        await fetch(`${API}/repos/${REPO}/issues/${issue.number}/comments`, {
          method: 'POST',
          headers: { ...ghHeaders(token), 'Content-Type': 'application/json' },
          body: JSON.stringify({ body: `⚠️ Private contact storage failed (ref ${ref}). Contact details were NOT published.` })
        });
      } catch (_) { /* best effort */ }
    }

    return json(res, 200, { ok: true, number: issue.number, url: issue.html_url });
  } catch (e) {
    console.error(`submit error: ${e.message}`);
    return json(res, 500, { ok: false, error: 'Internal error. Please try again.' });
  }
};
