// Cloudflare Pages Function: passes every /api call on to the server on Render, so the website and the API share
// one address. Sign-in cookies then work as before, with no cross-site settings.
//
// Settings (Pages project -> Settings -> Variables and Secrets):
//   API_ORIGIN       the Render address, e.g. https://ojas-xxxx.onrender.com (no trailing slash)
//   PROXY_SHARED_KEY a long random secret; the same value goes in Render as Proxy__SharedKey, so the server
//                    trusts the visitor address sent below instead of seeing every visitor as Cloudflare.

export async function onRequest({ request, env }) {
  if (!env.API_ORIGIN) return new Response('The website is not connected to the server yet (API_ORIGIN).', { status: 502 });

  const url = new URL(request.url);
  const target = new URL(url.pathname + url.search, env.API_ORIGIN);

  const headers = new Headers(request.headers);
  headers.delete('X-Ojas-Proxy-Key');
  headers.delete('X-Ojas-Client-IP');
  const visitor = request.headers.get('CF-Connecting-IP');
  if (env.PROXY_SHARED_KEY && visitor) {
    headers.set('X-Ojas-Proxy-Key', env.PROXY_SHARED_KEY);
    headers.set('X-Ojas-Client-IP', visitor);
  }
  headers.set('X-Forwarded-Host', url.host);

  const hasBody = request.method !== 'GET' && request.method !== 'HEAD';
  // Redirects are passed back to the browser unchanged; responses (including the live-class stream) are streamed.
  return fetch(target, { method: request.method, headers, body: hasBody ? request.body : undefined, redirect: 'manual' });
}
