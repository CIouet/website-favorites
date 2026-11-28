/* 网址收藏夹 · 图标本地缓存（只做这一件事，不接管任何页面导航请求） */
const ICON_CACHE = 'bm-icons-v1';

self.addEventListener('install', function () {
  self.skipWaiting();
});

self.addEventListener('activate', function (e) {
  e.waitUntil(self.clients.claim());
});

/* 页面说"这张图标加载成功了" → 这里抓一份存到本地缓存 */
self.addEventListener('message', function (e) {
  var d = e.data || {};
  if (d.type !== 'icon' || !d.url || !e.waitUntil) return;
  e.waitUntil(
    fetch(d.url, { mode: 'no-cors', credentials: 'omit', cache: 'no-store' })
      .then(function (res) {
        if (res && res.type === 'opaque') {
          return caches.open(ICON_CACHE).then(function (c) { return c.put(d.url, res); });
        }
      })
      .catch(function () {})
  );
});

/* 跨站点的图片请求：本地有就直接给，没有就走网络（不拦页面、不拦接口） */
self.addEventListener('fetch', function (e) {
  var req = e.request;
  if (req.destination !== 'image') return;
  var u = new URL(req.url);
  if (u.origin === self.location.origin) return;
  e.respondWith(
    caches.open(ICON_CACHE).then(function (c) {
      return c.match(req.url, { ignoreVary: true }).then(function (hit) {
        if (hit) return hit;
        return fetch(req).catch(function () {
          return new Response('', { status: 504, statusText: 'offline' });
        });
      });
    })
  );
});
