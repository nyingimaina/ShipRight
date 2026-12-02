/**
 * Stamps the service worker's cache name at build time. Kept in CommonJS so the build script and the tests can share
 * exactly one implementation.
 */
const BUILD_TOKEN = '__SHIPRIGHT_BUILD__';

function injectSwVersion(source, version) {
  const occurrences = source.split(BUILD_TOKEN).length - 1;
  if (occurrences === 0) {
    throw new Error(`sw.js is missing the ${BUILD_TOKEN} token; the cache name would never change between releases.`);
  }
  if (occurrences !== 1) {
    throw new Error(`sw.js must contain the ${BUILD_TOKEN} token exactly once, but it appears ${occurrences} times.`);
  }
  const cacheName = `shipright-${version}`;
  return { cacheName, source: source.replace(BUILD_TOKEN, cacheName) };
}

module.exports = { BUILD_TOKEN, injectSwVersion };
