const AI_AGENTS = [
  'gptbot', 'oai-searchbot', 'chatgpt-user', 'claudebot', 'claude-web',
  'anthropic-ai', 'ccbot', 'google-extended', 'perplexitybot', 'bytespider',
  'amazonbot', 'applebot-extended', 'meta-externalagent', 'meta-externalfetcher',
  'facebookexternalhit/1.1+anthropic', 'diffbot', 'youbot', 'cohere-ai',
  'imagesiftbot', 'omgili', 'omgilibot', 'webto.model', 'timpibot',
  'pangu.bot', 'kangaroo bot', 'scrapy'
];
const ALLOWED = /^\/(ai-summary\.txt|robots\.txt|sitemap\.xml)$/;
export default function middleware(request: Request): Response | undefined {
  const ua = (request.headers.get('user-agent') || '').toLowerCase();
  const path = new URL(request.url).pathname;
  if (!ALLOWED.test(path) && AI_AGENTS.some(a => ua.includes(a))) {
    return new Response(
      'AI access is not permitted on this site. Read /ai-summary.txt instead.\n',
      {
        status: 403,
        headers: {
          'Content-Type': 'text/plain; charset=utf-8',
          'X-Robots-Tag': 'noai, noimageai'
        }
      }
    );
  }
}
export const config = {
  matcher: ['/((?!api/|_vercel|favicon|apple-touch-icon|manifest.webmanifest|ai-summary|robots|sitemap).*)']
};
