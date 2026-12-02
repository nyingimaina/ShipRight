/**
 * The service worker is plain JavaScript that ships as-is. These tests load the real file into a small sandbox and
 * drive its events, so the shipped behaviour (not a copy of it) is what is checked.
 */
import fs from 'fs';
import path from 'path';

type AnyFn = (...args: any[]) => any;

interface FakeResponse {
  ok: boolean;
  headers: { get: (name: string) => string | null };
  clone: () => FakeResponse;
  arrayBuffer: () => Promise<ArrayBuffer>;
  body?: string;
}

function responseOf(body: string, contentLength?: number): FakeResponse {
  const length = contentLength ?? body.length;
  const res: FakeResponse = {
    ok: true,
    headers: { get: (name: string) => (name.toLowerCase() === 'content-length' ? String(length) : null) },
    clone: () => responseOf(body, contentLength),
    arrayBuffer: async () => {
      const bytes = Buffer.from(body, 'utf8');
      const copy = new Uint8Array(bytes.length);
      copy.set(bytes);
      return copy.buffer;
    },
    body,
  };
  return res;
}

function requestOf(url: string, mode = 'no-cors') {
  return { url, method: 'GET', mode } as unknown as Request;
}

function loadWorker() {
  const file = path.join(process.cwd(), 'public', 'sw.js');
  const source = fs.readFileSync(file, 'utf8').replace('__SHIPRIGHT_BUILD__', 'shipright-4.14.9');

  const listeners: Record<string, AnyFn> = {};
  const cachesByName = new Map<string, Map<string, FakeResponse>>();
  const handlesByName = new Map<string, any>();
  // Cache Storage keys everything by absolute URL, so the fake resolves relative strings the same way a browser does.
  const keyOf = (request: any) =>
    typeof request === 'string' ? new URL(request, 'https://app.test').href : request.url;
  const cacheFor = (name: string) => {
    if (!cachesByName.has(name)) cachesByName.set(name, new Map());
    if (handlesByName.has(name)) return handlesByName.get(name);
    const entries = cachesByName.get(name)!;
    const handle = {
      add: jest.fn(async (url: string) => {
        entries.set(keyOf(url), responseOf(url));
      }),
      put: jest.fn(async (request: any, response: FakeResponse) => {
        entries.set(keyOf(request), response);
      }),
      match: jest.fn(async (request: any) => entries.get(keyOf(request))),
      delete: jest.fn(async (request: any) => entries.delete(keyOf(request))),
    };
    handlesByName.set(name, handle);
    return handle;
  };

  const caches = {
    open: jest.fn(async (name: string) => cacheFor(name)),
    keys: jest.fn(async () => Array.from(cachesByName.keys())),
    delete: jest.fn(async (name: string) => cachesByName.delete(name)),
    match: jest.fn(async (request: any) => {
      const url = keyOf(request);
      for (const entries of cachesByName.values()) {
        if (entries.has(url)) return entries.get(url);
      }
      return undefined;
    }),
  };

  const fetchMock = jest.fn(async (_request: any) => responseOf('from-network'));
  const posted: any[] = [];
  const self = {
    addEventListener: (type: string, fn: AnyFn) => { listeners[type] = fn; },
    skipWaiting: jest.fn(async () => {}),
    location: { origin: 'https://app.test' },
    clients: {
      claim: jest.fn(async () => {}),
      matchAll: jest.fn(async () => [{ postMessage: (message: any) => posted.push(message) }]),
    },
  };

  // eslint-disable-next-line no-new-func
  new Function('self', 'caches', 'fetch', source)(self, caches, fetchMock);

  return { listeners, caches, cachesByName, fetchMock, self, posted, cacheFor };
}

function fetchEvent(request: Request) {
  return { request, respondWith: jest.fn(), waitUntil: jest.fn() } as any;
}

function installEvent() {
  return { waitUntil: jest.fn() } as any;
}

describe('service worker shell', () => {
  it('stamps the cache name from the build token so each release starts from a clean cache', () => {
    const source = fs.readFileSync(path.join(process.cwd(), 'public', 'sw.js'), 'utf8');
    expect(source.split('__SHIPRIGHT_BUILD__')).toHaveLength(2);
    expect(source).not.toMatch(/const VERSION = 'shipright-v\d/);
  });

  it('pre-caches the offline shell and takes over immediately when it installs', async () => {
    const { listeners, self, caches } = loadWorker();
    const event = installEvent();

    listeners.install(event);
    await Promise.all(event.waitUntil.mock.calls.map((call: any[]) => call[0]));

    const cache = await caches.open('shipright-4.14.9');
    const cached = (cache.add as jest.Mock).mock.calls.map((call: any[]) => call[0]);
    expect(cached).toContain('/offline.html');
    expect(cached).toContain('/manifest.webmanifest');
    expect(self.skipWaiting).toHaveBeenCalled();
    expect(self.clients.claim).not.toHaveBeenCalled();
  });

  it('deletes caches from older builds and keeps the current one', async () => {
    const { listeners, cachesByName } = loadWorker();
    cachesByName.set('shipright-4.13.3', new Map());
    cachesByName.set('shipright-4.14.9', new Map());

    const event = installEvent();
    listeners.activate(event);
    await Promise.all(event.waitUntil.mock.calls.map((call: any[]) => call[0]));

    expect(cachesByName.has('shipright-4.13.3')).toBe(false);
    expect(cachesByName.has('shipright-4.14.9')).toBe(true);
  });

  it('leaves hashed Next.js bundles to the browser cache instead of caching them itself', () => {
    const { listeners, fetchMock } = loadWorker();
    const event = fetchEvent(requestOf('https://app.test/_next/static/chunks/pages/projects-abc123.js'));

    listeners.fetch(event);

    expect(event.respondWith).not.toHaveBeenCalled();
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it('serves a complete cached shell asset without touching the network', async () => {
    const { listeners, cacheFor } = loadWorker();
    const cached = responseOf('font-bytes');
    await cacheFor('shipright-4.14.9').put('https://app.test/fonts/manrope-latin.woff2', cached);
    const event = fetchEvent(requestOf('https://app.test/fonts/manrope-latin.woff2'));

    listeners.fetch(event);
    const answered = await event.respondWith.mock.calls[0][0];

    expect(answered).toBe(cached);
  });

  it('drops a cached copy that does not match its Content-Length and fetches a fresh one', async () => {
    const { listeners, cacheFor, fetchMock } = loadWorker();
    const truncated = responseOf('short', 40);
    await cacheFor('shipright-4.14.9').put('https://app.test/icons/icon-192.png', truncated);
    const event = fetchEvent(requestOf('https://app.test/icons/icon-192.png'));

    listeners.fetch(event);
    const answered = await event.respondWith.mock.calls[0][0];

    expect(fetchMock).toHaveBeenCalledWith(event.request);
    expect(answered.body).toBe('from-network');
  });

  it('keeps pages network-first so a deploy is picked up on the next visit', async () => {
    const { listeners, fetchMock } = loadWorker();
    const event = fetchEvent(requestOf('https://app.test/projects', 'navigate'));

    listeners.fetch(event);
    const answered = await event.respondWith.mock.calls[0][0];

    expect(fetchMock).toHaveBeenCalledWith(event.request);
    expect(answered.body).toBe('from-network');
  });

  it('never caches API responses', () => {
    const { listeners } = loadWorker();
    const event = fetchEvent(requestOf('https://app.test/api/health'));

    listeners.fetch(event);

    expect(event.respondWith).not.toHaveBeenCalled();
  });

  it('falls back to the offline page when a page cannot be fetched or matched', async () => {
    const { listeners, cacheFor, fetchMock } = loadWorker();
    fetchMock.mockRejectedValueOnce(new Error('offline'));
    await cacheFor('shipright-4.14.9').put('https://app.test/offline.html', responseOf('offline-page'));
    const event = fetchEvent(requestOf('https://app.test/projects', 'navigate'));

    listeners.fetch(event);
    const answered = await event.respondWith.mock.calls[0][0];

    expect(answered.body).toBe('offline-page');
  });

  it('tells open pages when a new build has taken over', async () => {
    const { listeners, posted } = loadWorker();
    const event = installEvent();
    listeners.activate(event);
    await Promise.all(event.waitUntil.mock.calls.map((call: any[]) => call[0]));

    expect(posted.some((message) => message?.type === 'shipright:updated')).toBe(true);
  });
});
