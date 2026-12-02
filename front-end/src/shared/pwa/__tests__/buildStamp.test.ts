/**
 * The service worker's cache name must follow the release. This is the one place that rewrites it, and the build fails
 * loudly rather than shipping a worker that would keep an old cache alive.
 */
const { BUILD_TOKEN, injectSwVersion } = require('../../../../scripts/inject-sw-version.cjs');

describe('injectSwVersion', () => {
  it('replaces the build token with a release scoped cache name', () => {
    const stamped = injectSwVersion(`const VERSION = '${BUILD_TOKEN}';`, '4.14.9');

    expect(stamped.cacheName).toBe('shipright-4.14.9');
    expect(stamped.source).toBe("const VERSION = 'shipright-4.14.9';");
  });

  it('refuses a worker that lost the token', () => {
    expect(() => injectSwVersion("const VERSION = 'shipright-v4.13.3';", '4.14.9'))
      .toThrow(/token/i);
  });

  it('refuses a worker where the token appears more than once', () => {
    expect(() => injectSwVersion(`${BUILD_TOKEN}\n${BUILD_TOKEN}`, '4.14.9'))
      .toThrow(/exactly once/i);
  });
});
