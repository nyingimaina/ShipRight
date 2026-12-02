/* ShipRight's installable shell.
   Pages are network-first so a deploy is picked up on the next visit, with the last copy and a calm offline page as the
   fallback. Only the shell (icons, fonts, manifest, offline page) is cached here: hashed Next.js bundles are left to the
   browser's own cache, because a copy cached by us can outlive the build it belongs to and then poison the page.
   API calls are never cached. */
const VERSION = '__SHIPRIGHT_BUILD__';
const CORE = [
  '/offline.html',
  '/manifest.webmanifest',
  '/icons/icon-192.png',
  '/icons/icon-512.png',
  '/icons/icon-maskable-512.png',
  '/icons/apple-touch-icon.png',
  '/icon.svg',
  '/fonts/manrope-latin.woff2',
  '/fonts/jetbrains-mono-latin.woff2',
];

/** The shell is what has to survive a bad connection; application bundles are not part of it. */
const SHELL_FILE = /\.(?:png|jpg|jpeg|svg|webp|gif|ico|woff2?|ttf|otf)$/i;

function isShellAsset(url) {
  return url.pathname.startsWith('/icons/')
    || url.pathname === '/manifest.webmanifest'
    || url.pathname === '/offline.html'
    || SHELL_FILE.test(url.pathname);
}

self.addEventListener('install', (event) => {
  event.waitUntil((async () => {
    const cache = await caches.open(VERSION);
    await Promise.allSettled(CORE.map((url) => cache.add(url)));
    await self.skipWaiting();
  })());
});

self.addEventListener('activate', (event) => {
  event.waitUntil((async () => {
    const keys = await caches.keys();
    await Promise.all(keys.filter((key) => key !== VERSION).map((key) => caches.delete(key)));
    await self.clients.claim();
    // A new build just took over. Tell the pages that are open so they can offer a reload instead of running old code.
    const pages = await self.clients.matchAll({ type: 'window' });
    pages.forEach((page) => page.postMessage({ type: 'shipright:updated', version: VERSION }));
  })());
});

/** Caching is an optimisation, never a requirement: a full disk or a private window must not break the response. */
async function remember(request, response) {
  try {
    const cache = await caches.open(VERSION);
    await cache.put(request, response.clone());
  } catch {
    /* keep the response anyway */
  }
}

/** A body cut short by a restart would otherwise be served for ever, so compare it with the length it promised. */
async function isWhole(response) {
  const declared = response.headers.get('content-length');
  if (!declared) return true;
  try {
    const body = await response.clone().arrayBuffer();
    return body.byteLength === Number(declared);
  } catch {
    return false;
  }
}

async function fetchFresh(request) {
  const response = await fetch(request);
  if (response.ok) void remember(request, response);
  return response;
}

async function forget(request) {
  try {
    const cache = await caches.open(VERSION);
    await cache.delete(request);
  } catch {
    /* nothing to clean up */
  }
}

self.addEventListener('fetch', (event) => {
  const request = event.request;
  if (request.method !== 'GET') return;

  const url = new URL(request.url);
  if (url.origin !== self.location.origin) return;
  if (url.pathname.startsWith('/api/') || url.pathname === '/sw.js' || url.pathname === '/version.json') return;

  if (request.mode === 'navigate') {
    event.respondWith((async () => {
      try {
        const response = await fetch(request);
        if (response.ok) void remember(request, response);
        return response;
      } catch {
        return (await caches.match(request)) || (await caches.match('/offline.html'));
      }
    })());
    return;
  }

  if (!isShellAsset(url)) return;

  event.respondWith((async () => {
    const hit = await caches.match(request);
    if (hit && await isWhole(hit)) return hit;
    if (hit) await forget(request);
    return fetchFresh(request);
  })());
});
