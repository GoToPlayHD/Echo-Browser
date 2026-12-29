// Von Echo-Browser eingefügt. Für Erweiterungen ist in WebView2 jeder Tab ein eigenes Fenster, auch ihr eigenes Popup.
// "Der aktive Tab im aktuellen Fenster" wäre deshalb das Popup selbst. Diese Schicht zeigt der Erweiterung Echos Tabs so,
// wie Chrome es täte. Sie läuft vor dem Code der Erweiterung: im Hintergrund (Service Worker) und in Popup und Seitenleiste.
(() => {
  if (!location.protocol.startsWith('chrome-extension')) return; // eingebettete Webseiten im Popup gehen Echo nichts an

  const namespaces = [self.chrome, self.browser].filter(n => n && n.tabs && !n.tabs.__echoCompat);
  if (namespaces.length === 0) return;

  const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));

  /* ---------- Was Echo weiß ---------- */

  // Echo legt in Popup und Seitenleiste den genauen Stand ab: { windows: [{ id, active, ids: [...] }], hidden: [...] } – das
  // aktuelle Fenster zuerst. ids sind die Nummern der einzelnen Tabs als "Fenster", active ist die des vorderen Tabs, id die
  // feste Nummer des Echo-Fensters; hidden sind Popups und Seitenleisten von Erweiterungen. Rahmen fragen die oberste Seite,
  // nur die hält Echo aktuell.
  const pageState = () => {
    try { return top.__echoTabs || self.__echoTabs; } catch { return self.__echoTabs; }
  };
  const isPage = Boolean(pageState());

  // Der Hintergrund kennt den Stand nicht, kann aber eine offene Seite der Erweiterung danach fragen
  const channel = typeof BroadcastChannel === 'function' ? new BroadcastChannel('echo-compat') : null;
  const waiting = new Map();
  let askedAt = 0, nextQuestion = 0;

  async function askPage(question, patience) {
    if (!channel || !self.clients || Date.now() - askedAt < 2000) return undefined;
    if ((await self.clients.matchAll({ type: 'window', includeUncontrolled: true })).length === 0) return undefined;
    const id = `${Date.now()}-${nextQuestion++}`;
    const reply = new Promise(resolve => waiting.set(id, resolve));
    channel.postMessage({ id, question });
    const answer = await Promise.race([reply, sleep(patience)]);
    waiting.delete(id);
    // Es ist nur eine gewöhnliche Seite offen (Optionen in einem Tab): nicht bei jeder Abfrage erneut warten
    if (!answer) askedAt = Date.now();
    return answer;
  }

  if (channel) {
    channel.onmessage = async ({ data }) => {
      if (data.question && isPage && self === top) {
        const answer = data.question.capture ? await captureThroughEcho(data.question.capture) : { state: pageState() };
        channel.postMessage({ id: data.id, answer });
      } else if (data.answer) {
        waiting.get(data.id)?.(data.answer);
      }
    };
  }

  const currentState = async () => pageState() || (await askPage({ tabs: true }, 150))?.state;

  // Ein Bild der Seite erlaubt Chromium nur mit Zugriff auf alle Websites. Echo macht es selbst, wenn die Erweiterung diese
  // eine Website lesen darf (Views/ExtensionView.xaml.cs)
  let nextCapture = 0;
  const captures = new Map();
  async function captureThroughEcho(options) {
    if (self !== top || !self.chrome.webview) return undefined;
    const id = nextCapture++;
    const reply = new Promise(resolve => captures.set(id, resolve));
    self.chrome.webview.postMessage({ type: 'capture', id, format: options.format === 'jpeg' ? 'jpeg' : 'png' });
    const image = await Promise.race([reply, sleep(5000)]);
    captures.delete(id);
    return image ? { image } : undefined;
  }
  if (isPage && self === top) self.__echoCaptured = (id, image) => captures.get(id)?.(image);

  /* ---------- Tabwechsel ---------- */

  const onTabsChanged = [];
  if (isPage) {
    self.__echoTabsChanged = () => {
      onTabsChanged.forEach(handler => handler());
      for (let i = 0; i < frames.length; i++) {
        try { frames[i].__echoTabsChanged?.(); } catch { /* fremde Seite */ }
      }
    };
  }

  for (const api of namespaces) {
    if (!api.tabs.__echoCompat) install(api); // chrome und browser teilen sich ihre Objekte: nicht doppelt
  }

  function install(api) {
    const tabs = api.tabs, windows = api.windows;
    const original = (owner, name) => owner[name].bind(owner);
    const query = original(tabs, 'query'), getTab = original(tabs, 'get');
    const getWindow = windows && original(windows, 'get'), getWindows = windows && original(windows, 'getAll');

    const call = (fn, ...args) => new Promise((resolve, reject) => fn(...args, value => {
      const error = api.runtime.lastError;
      if (error) reject(new Error(error.message)); else resolve(value);
    }));

    // Chrome bietet jede Funktion mit Callback und mit Promise an
    function answer(args, work) {
      const callback = typeof args[args.length - 1] === 'function' ? args.pop() : null;
      const promise = work(args);
      if (!callback) return promise;
      promise.then(value => callback(value), () => callback());
    }

    function replace(owner, name, work) {
      if (owner && owner[name]) owner[name] = (...args) => answer(args, work);
    }

    /* ---------- Echos Fenster und Tabs ---------- */

    const isExtensionPage = tab => (tab.url || tab.pendingUrl || '').startsWith('chrome-extension:');

    // Liefert [{ id, tabs, active, realId }], das aktuelle Fenster zuerst; die Tabs mit den Angaben, die Chrome gäbe.
    // realId ist die Nummer, unter der WebView2 den vorderen Tab kennt.
    async function echoWindows() {
      const [all, state] = await Promise.all([call(query, {}), currentState()]);
      if (state) {
        const byWindow = new Map(all.map(tab => [tab.windowId, tab]));
        const lists = state.windows.map(w => w.ids.map(id => byWindow.get(id)).filter(Boolean));
        // Eben erst entstandene oder schlafende Tabs kennt der Stand noch nicht
        const known = new Set([...state.hidden, ...state.windows.flatMap(w => w.ids)]);
        lists[0]?.push(...all.filter(tab => !known.has(tab.windowId)));
        return lists.map((list, i) => arrange(list, state.windows[i].active, state.windows[i].id)).filter(w => w.tabs.length > 0);
      }

      // Kein Stand: Vorne ist, was den Fokus hat, sonst was ihn zuletzt hatte. Der Fokus geht vor, denn ein im Hintergrund
      // geöffneter Tab gilt beim Entstehen als gerade benutzt. Seiten von Erweiterungen sind meist Popups und Seitenleisten
      const pages = all.filter(tab => !isExtensionPage(tab));
      const list = pages.length > 0 ? pages : all;
      const focused = getWindows ? (await call(getWindows, {})).find(w => w.focused)?.id : undefined;
      const active = list.find(tab => tab.windowId === focused) ||
        list.reduce((best, tab) => !best || (tab.lastAccessed || 0) > (best.lastAccessed || 0) ? tab : best, null);
      return active ? [arrange(list, active.windowId, Math.min(...list.map(tab => tab.windowId)))] : [];
    }

    function arrange(list, realId, id) {
      const result = list.map((tab, index) => {
        const isActive = tab.windowId === realId;
        return { ...tab, windowId: id, index, active: isActive, highlighted: isActive, selected: isActive };
      });
      return { id, realId, tabs: result, active: result.find(tab => tab.active) || null };
    }

    const activeTab = async () => (await echoWindows())[0]?.active || null;
    const asChromeWould = async tab => (await echoWindows()).flatMap(w => w.tabs).find(t => t.id === tab.id) || tab;

    // -2 meint das aktuelle Fenster. Eine Nummer, die es nicht mehr gibt, hat die Erweiterung früher von uns bekommen
    const findWindow = (list, id) => (id === undefined || id === null || id === -2 ? undefined : list.find(w => w.id === id)) || list[0];

    /* ---------- chrome.tabs ---------- */

    replace(tabs, 'query', async ([info]) => {
      const { active, highlighted, currentWindow, lastFocusedWindow, windowId, windowType, index, ...rest } = info || {};
      const matching = new Set((await call(query, rest)).map(tab => tab.id));
      const list = await echoWindows();
      if (windowType && windowType !== 'normal') return [];

      const isCurrent = currentWindow ?? lastFocusedWindow;
      const wanted = windowId === undefined || windowId === -1 ? undefined : findWindow(list, windowId);
      return list
        .filter((w, i) => (isCurrent === undefined || isCurrent === (i === 0)) && (wanted === undefined || w === wanted))
        .flatMap(w => w.tabs)
        .filter(tab => matching.has(tab.id) &&
          (active === undefined || tab.active === active) &&
          (highlighted === undefined || tab.highlighted === highlighted) &&
          (index === undefined || tab.index === index));
    });

    replace(tabs, 'get', async ([id]) => asChromeWould(await call(getTab, id)));

    // Ein Popup ist in Chrome kein Tab – daran erkennen Erweiterungen, wo ihre Seite gerade läuft
    if (isPage) replace(tabs, 'getCurrent', async () => undefined);

    // Ohne Tab-Nummer meinen diese Funktionen den aktiven Tab, hier also nicht das Popup
    for (const name of ['update', 'reload', 'goBack', 'goForward', 'setZoom', 'getZoom', 'setZoomSettings', 'getZoomSettings',
      'detectLanguage', 'executeScript', 'insertCSS', 'removeCSS']) {
      if (!tabs[name]) continue;
      const run = original(tabs, name);
      replace(tabs, name, async args => {
        // Bei setZoom(1.5) ist die eine Zahl der Faktor, nicht der Tab
        if (typeof args[0] !== 'number' || (name === 'setZoom' && args.length === 1)) {
          const target = await activeTab();
          if (target) args = [target.id, ...(args[0] == null ? args.slice(1) : args)];
        }
        const result = await call(run, ...args);
        // WebView2 liefert bei update() kein Tab-Objekt zurück
        return name === 'update' && result?.id === undefined && typeof args[0] === 'number' ? asChromeWould(await call(getTab, args[0])) : result;
      });
    }

    if (tabs.captureVisibleTab) {
      const capture = original(tabs, 'captureVisibleTab');
      replace(tabs, 'captureVisibleTab', async args => {
        const hasWindow = typeof args[0] === 'number';
        const options = (hasWindow || args[0] == null ? args[1] : args[0]) || {};
        const target = findWindow(await echoWindows(), hasWindow ? args[0] : undefined);
        try {
          return await call(capture, target ? target.realId : args[0], options);
        } catch (error) {
          const made = isPage ? await captureThroughEcho(options) : await askPage({ capture: options }, 6000);
          if (made?.image) return made.image;
          throw error;
        }
      });
    }

    // WebView2 liefert bei create() kein Tab-Objekt zurück, obwohl der Tab entsteht. Manche Erweiterungen merken sich
    // tab.id, um danach in genau diesen Tab zu schreiben (Anmeldung im Postfach) – ohne ID bliebe die Seite leer
    if (tabs.create) {
      const create = original(tabs, 'create');
      replace(tabs, 'create', async ([props]) => {
        const { windowId, ...rest } = props || {}; // unsere Nummer kennt WebView2 nicht
        const before = new Set((await call(query, {})).map(tab => tab.id));
        const created = await call(create, rest);
        if (created?.id !== undefined) return asChromeWould(created);
        for (let i = 0; i < 50; i++) {
          const fresh = (await call(query, {})).filter(tab => !before.has(tab.id));
          if (fresh.length > 0) {
            const url = rest.url;
            return asChromeWould(fresh.find(tab => url && (tab.pendingUrl === url || tab.url === url)) || fresh[fresh.length - 1]);
          }
          await sleep(100);
        }
      });
    }

    /* ---------- chrome.windows ---------- */

    if (windows) {
      const describe = async (w, isCurrent, options) => {
        const info = await call(getWindow, w.active ? w.realId : w.id, {}).catch(() => ({}));
        return { ...info, id: w.id, type: 'normal', focused: isCurrent, ...(options?.populate ? { tabs: w.tabs } : {}) };
      };
      const current = async ([options]) => {
        const [first] = await echoWindows();
        return first && describe(first, true, options);
      };
      replace(windows, 'getCurrent', current);
      replace(windows, 'getLastFocused', current);
      replace(windows, 'getAll', async ([options]) => {
        if (options?.windowTypes && !options.windowTypes.includes('normal')) return [];
        return Promise.all((await echoWindows()).map((w, i) => describe(w, i === 0, options)));
      });
      replace(windows, 'get', async ([id, options]) => {
        const list = await echoWindows(), w = findWindow(list, id);
        return w ? describe(w, w === list[0], options) : call(getWindow, id, options || {});
      });
      if (windows.update) {
        const update = original(windows, 'update');
        replace(windows, 'update', async ([id, changes]) => {
          const w = findWindow(await echoWindows(), id);
          return call(update, w ? w.realId : id, changes || {});
        });
      }
    }

    /* ---------- Ereignisse ---------- */

    // Den Tab so zeigen wie bei query(): In WebView2 hieße es bei jedem "active"
    for (const [name, position] of [['onUpdated', 2], ['onCreated', 0]]) {
      const event = tabs[name];
      if (!event) continue;
      const add = original(event, 'addListener'), remove = original(event, 'removeListener');
      const wrappers = new Map();
      event.addListener = (listener, ...rest) => {
        const wrapper = async (...args) => {
          args[position] = await asChromeWould(args[position]);
          listener(...args);
        };
        wrappers.set(listener, wrapper);
        add(wrapper, ...rest); // sofort: Nur dann weckt das Ereignis einen schlafenden Service Worker
      };
      event.removeListener = listener => {
        if (wrappers.has(listener)) remove(wrappers.get(listener));
        wrappers.delete(listener);
      };
      event.hasListener = listener => wrappers.has(listener);
      event.hasListeners = () => wrappers.size > 0;
    }

    // WebView2 meldet onActivated auch für Popups und beim Entstehen eines Hintergrund-Tabs, beim Wechsel zwischen zwei
    // sichtbaren Seiten dagegen gar nicht. Deshalb bei jedem Anzeichen selbst nachsehen, welcher Tab jetzt vorne ist
    if (tabs.onActivated) {
      const event = tabs.onActivated;
      const add = original(event, 'addListener');
      const listeners = new Set();
      let lastActive;
      const check = async () => {
        const tab = await activeTab();
        if (!tab || tab.id === lastActive) return;
        lastActive = tab.id;
        for (const listener of [...listeners]) listener({ tabId: tab.id, windowId: tab.windowId });
      };

      if (isPage) {
        activeTab().then(tab => { lastActive ??= tab?.id; });
        onTabsChanged.push(check);
      }
      event.addListener = listener => {
        if (listeners.size === 0 && !isPage) {
          add(check);
          windows?.onFocusChanged?.addListener(id => { if (id !== -1) check(); });
        }
        listeners.add(listener);
      };
      event.removeListener = listener => { listeners.delete(listener); };
      event.hasListener = listener => listeners.has(listener);
      event.hasListeners = () => listeners.size > 0;
    }

    tabs.__echoCompat = true;
  }
})();
