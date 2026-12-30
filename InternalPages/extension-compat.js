// Von Echo-Browser eingefügt. Für Erweiterungen ist in WebView2 jeder Tab ein eigenes Fenster, auch ihr eigenes Popup.
// "Der aktive Tab im aktuellen Fenster" wäre deshalb das Popup selbst. Diese Schicht zeigt der Erweiterung Echos Tabs so,
// wie Chrome es täte. Sie läuft vor dem Code der Erweiterung: im Hintergrund (Service Worker) und in Popup und Seitenleiste.
(() => {
  if (!location.protocol.startsWith('chrome-extension')) return; // eingebettete Webseiten im Popup gehen Echo nichts an

  const namespaces = [self.chrome, self.browser].filter(n => n && n.tabs && !n.tabs.__echoCompat);
  if (namespaces.length === 0) return;

  const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));

  /* ---------- Was Echo weiß ---------- */

  // Echo legt in Popup und Seitenleiste den genauen Stand ab: { windows: [{ id, active, ids: [...] }], focused, hidden: [...] }
  // – das Fenster dieser Seite zuerst. ids sind die Nummern der einzelnen Tabs als "Fenster", active ist die des vorderen
  // Tabs, id die feste Nummer des Echo-Fensters; focused ist das zuletzt benutzte Fenster, hidden sind Popups und
  // Seitenleisten von Erweiterungen. Rahmen fragen die oberste Seite, nur die hält Echo aktuell.
  const pageState = () => {
    try { return top.__echoTabs || self.__echoTabs; } catch { return self.__echoTabs; }
  };
  const isPage = Boolean(pageState());

  // Der Hintergrund kennt den Stand nicht, kann aber eine offene Seite der Erweiterung danach fragen
  const channel = typeof BroadcastChannel === 'function' ? new BroadcastChannel('echo-compat') : null;
  const pageId = isPage && self === top ? crypto.randomUUID() : undefined;
  const waiting = new Map();
  let askedAt = 0, nextQuestion = 0;

  // Diese Sperre gehört der Seite, solange es sie gibt. Bekommt sie ein anderer, ist die Seite weg
  const lockOf = page => `echo-page-${page}`;
  if (pageId) navigator.locks.request(lockOf(pageId), () => new Promise(() => {}));

  async function hasOpenPage() {
    if (self.clients) return (await self.clients.matchAll({ type: 'window', includeUncontrolled: true })).length > 0;
    return (self.chrome.extension?.getViews?.() || []).some(view => view.__echoTabs); // Hintergrundseite (Manifest V2)
  }

  async function askPage(question, patience) {
    if (!channel || Date.now() - askedAt < 2000 || !await hasOpenPage()) return undefined;
    const id = `${Date.now()}-${nextQuestion++}`;
    const ends = [new Promise(resolve => waiting.set(id, resolve)), sleep(patience)], over = new AbortController();
    channel.postMessage({ id, question });
    if (question.page) ends.push(navigator.locks.request(lockOf(question.page), { signal: over.signal }, () => undefined).catch(() => undefined));
    const answer = await Promise.race(ends);
    over.abort();
    waiting.delete(id);
    // Es ist nur eine gewöhnliche Seite offen (Optionen in einem Tab): nicht bei jeder Abfrage erneut warten
    if (!answer) askedAt = Date.now();
    return answer;
  }

  if (channel) {
    channel.onmessage = async ({ data }) => {
      const { question } = data;
      if (question && isPage && self === top) {
        if (question.page && question.page !== pageId) return; // Popup und Seitenleiste zugleich offen: nicht doppelt
        if (question.until < Date.now()) return; // der Hintergrund hat sich inzwischen selbst geholfen
        const answer = question.request ? { value: await askEcho(question.request) } : { state: pageState(), page: pageId };
        channel.postMessage({ id: data.id, answer });
      } else if (data.answer) {
        waiting.get(data.id)?.(data.answer);
      } else if (data.changed && !isPage) {
        askedAt = 0;
        onTabsChanged.forEach(handler => handler());
      }
    };
    if (isPage && self === top) channel.postMessage({ changed: true }); // ab jetzt gibt es jemanden, der antwortet
  }

  // Gleichzeitige Abfragen teilen sich eine Frage. Für den Hintergrund ist das zuletzt benutzte Fenster das aktuelle, für
  // Popup und Seitenleiste das eigene
  let asking = null, answeringPage, lastNumber = 1; // die Nummern der Echo-Fenster beginnen bei 1 (MainWindow.ExtensionTabs.cs)
  async function currentState() {
    if (isPage) return pageState();
    asking ??= askPage({ tabs: true }, 150).finally(() => { asking = null; });
    const { state, page } = await asking || {};
    answeringPage = page;
    if (!state) return undefined;
    lastNumber = state.focused;
    return { ...state, windows: [...state.windows].sort((a, b) => (b.id === state.focused) - (a.id === state.focused)) };
  }

  // Zwei Dinge macht Echo selbst (Views/ExtensionView.xaml.cs): ein Bild der Seite – Chromium erlaubt es nur mit Zugriff auf
  // alle Websites – und neue Tabs, sonst sähe jeder wie ein angeklickter Link aus und schlösse das Popup. Rahmen fragen
  // über die oberste Seite
  let nextRequest = Math.floor(Math.random() * 1e9); // sonst bekäme eine Seite die Antwort für ihre Vorgängerin
  const requests = new Map();
  async function askEcho(request) {
    if (self !== top) {
      try { return await top.__echoAsk(request); } catch { return undefined; }
    }
    if (!self.chrome.webview) return undefined;
    const id = nextRequest++;
    const reply = new Promise(resolve => requests.set(id, resolve));
    self.chrome.webview.postMessage({ ...request, id });
    const answer = await Promise.race([reply, sleep(5000)]);
    requests.delete(id);
    return answer ?? undefined;
  }
  if (isPage && self === top) {
    self.__echoAsk = askEcho;
    self.__echoAnswer = (id, answer) => requests.get(id)?.(answer);
  }

  // Der Hintergrund hat selbst keine Verbindung zu Echo, eine offene Seite der Erweiterung aber schon. Liefert { value };
  // ohne value, wenn die Seite verschwand, bevor Echos Antwort da war – und gar nichts, wenn niemand offen ist
  async function askEchoThroughPage(request) {
    if (isPage) return { value: await askEcho(request) };
    const state = await currentState();
    if (!state) return undefined;
    // Für den Hintergrund zählt das zuletzt benutzte Fenster, nicht das, in dem die Seite steckt
    const question = { page: answeringPage, request: { ...request, window: state.focused }, until: Date.now() + 6000 };
    return { value: (await askPage(question, 6000))?.value };
  }

  /* ---------- Tabwechsel ---------- */

  // Echo ruft __echoTabsChanged in Popup und Seitenleiste auf; von dort erfahren es Rahmen und Hintergrund
  const onTabsChanged = [];
  if (isPage) {
    self.__echoTabsChanged = () => {
      onTabsChanged.forEach(handler => handler());
      if (self === top) channel?.postMessage({ changed: true });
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

    const manifest = api.runtime.getManifest(), root = api.runtime.getURL('');
    const addressOf = tab => tab.url || tab.pendingUrl || '';
    const isOwnManifest = tab => addressOf(tab) === root + 'manifest.json'; // Echos Ladeseite
    const isOwnPage = tab => addressOf(tab).startsWith(root);
    const isForeignPage = tab => addressOf(tab).startsWith('chrome-extension:') && !isOwnPage(tab);
    // Ohne die Berechtigung "tabs" fehlt die Adresse ganz, das ist etwas anderes als eine leere Seite
    const isBlank = tab => tab.url === '' || tab.url === 'about:blank';

    // Eigene Seiten, die ein Popup oder eine Seitenleiste sein können. Alle anderen (Optionen) stehen in einem Tab
    const pathOf = address => { try { return new URL(address, root).pathname; } catch { return ''; } };
    const action = api.action || api.browserAction;
    const viewPages = [(manifest.action || manifest.browser_action || manifest.page_action)?.default_popup, manifest.side_panel?.default_path, 'manifest.json']
      .filter(Boolean).map(pathOf);
    async function findTabs(all) {
      const popup = action?.getPopup ? await call(action.getPopup.bind(action), {}).catch(() => '') : '';
      const views = new Set(popup ? [...viewPages, pathOf(popup)] : viewPages);
      const found = all.filter(tab => !isForeignPage(tab) && !(isOwnPage(tab) && views.has(pathOf(addressOf(tab)))));
      return found.length > 0 ? found : all;
    }

    // Liefert [{ id, tabs, active, realId, realIds }], das aktuelle Fenster zuerst; die Tabs mit den Angaben, die Chrome gäbe.
    // realIds sind die Nummern, unter denen WebView2 die Tabs kennt, realId ist die des vorderen.
    async function echoWindows() {
      const [all, state] = await Promise.all([call(query, {}), currentState()]);
      if (state) {
        const byWindow = new Map(all.map(tab => [tab.windowId, tab]));
        const lists = state.windows.map(w => w.ids.map(id => byWindow.get(id)).filter(Boolean));
        // Eben erst entstandene oder schlafende Tabs kennt der Stand noch nicht
        const known = new Set([...state.hidden, ...state.windows.flatMap(w => w.ids)]);
        lists[0]?.push(...all.filter(tab => !known.has(tab.windowId) && !isForeignPage(tab) && !isOwnManifest(tab)));
        return lists.flatMap((list, i) => arrange(list, state.windows[i].active, state.windows[i].id));
      }

      return guessWindows(all);
    }

    // Kein Stand: Vorne ist, was den Fokus hat, sonst was ihn zuletzt hatte. Der Fokus geht vor, denn ein im Hintergrund
    // geöffneter Tab gilt beim Entstehen als gerade benutzt
    let knownBlank;
    const lastUsed = list => list.reduce((best, tab) => !best || (tab.lastAccessed || 0) > (best.lastAccessed || 0) ? tab : best, null);
    async function guessWindows(all, waitedFor) {
      const list = await findTabs(all);
      const focused = getWindows ? (await call(getWindows, {})).find(w => w.focused)?.id : undefined;
      const active = list.find(tab => tab.windowId === focused) || lastUsed(list);
      if (!active) return [];
      // Leer beginnt auch ein Popup, das sich gerade öffnet. Einen Augenblick später ist es eine Seite einer Erweiterung
      if (isBlank(active) && active.id !== knownBlank) {
        if (active.id !== waitedFor) {
          await sleep(250);
          return guessWindows(await call(query, {}), active.id);
        }
        knownBlank = active.id;
      }
      return arrange(list, active.windowId, lastNumber).map(w => ({ ...w, isGuess: true }));
    }

    // Die Tabs eines Echo-Fensters (echoId) aus Sicht der Erweiterung, das vordere Fenster zuerst: Was sie mit windows.create()
    // geöffnet hat, ist für sie ein eigenes Fenster. Steht so eines vorne, ist im anderen der zuletzt benutzte Tab der aktive
    const openedWindows = new Set();
    function arrange(list, front, echoId) {
      const isOwn = tab => openedWindows.has(tab.windowId), own = list.filter(isOwn), others = list.filter(tab => !isOwn(tab));
      const active = others.find(tab => tab.windowId === front) || (own.some(tab => tab.windowId === front) ? lastUsed(others) : undefined);
      return [...(others.length > 0 ? [asWindow(others, active, echoId)] : []), ...own.map(tab => asWindow([tab], tab, tab.windowId))]
        .map(w => ({ ...w, echoId, realId: w.realId ?? front, isFront: (w.realId ?? front) === front }))
        .sort((a, b) => b.isFront - a.isFront);
    }

    function asWindow(list, active, id) {
      const shown = list.map((tab, index) => ({ ...tab, windowId: id, index, active: tab === active, highlighted: tab === active, selected: tab === active }));
      return { id, realId: active?.windowId, realIds: list.map(tab => tab.windowId), tabs: shown, active: shown.find(tab => tab.active) || null };
    }

    const activeTab = async () => (await echoWindows())[0]?.active || null;
    const asChromeWould = async tab => (await echoWindows()).flatMap(w => w.tabs).find(t => t.id === tab.id) || tab;

    // -2 meint das aktuelle Fenster. In sender.tab steht die Nummer, unter der WebView2 den einzelnen Tab kennt, gemeint ist
    // sein Fenster. Eine Nummer, die es gar nicht mehr gibt, hat die Erweiterung früher von uns bekommen
    function findWindow(list, id) {
      const w = typeof id === 'number' && id !== -2 ? list.find(w => w.id === id || w.realIds.includes(id)) : undefined;
      return w || (openedWindows.has(id) ? undefined : list[0]);
    }

    // Für Popup und Seitenleiste ist das zuletzt benutzte Fenster nicht unbedingt das eigene
    const lastFocused = list => list.find(w => w.echoId === (isPage ? pageState().focused : undefined)) || list[0];

    /* ---------- chrome.tabs ---------- */

    replace(tabs, 'query', async ([info]) => {
      const { active, highlighted, currentWindow, lastFocusedWindow, windowId, windowType, index, ...rest } = info || {};
      const matching = new Set((await call(query, rest)).map(tab => tab.id));
      const list = await echoWindows();
      if (windowType && windowType !== 'normal') return [];

      const focused = lastFocused(list);
      const wanted = windowId === undefined || windowId === -1 ? list : [findWindow(list, windowId)].filter(Boolean);
      return wanted
        .filter(w => (currentWindow === undefined || currentWindow === (w === list[0])) &&
          (lastFocusedWindow === undefined || lastFocusedWindow === (w === focused)))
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
          // Ohne Angabe liefert Chrome JPEG
          const request = { type: 'capture', format: options.format === 'png' ? 'png' : 'jpeg', tab: target?.realId };
          const answer = await askEchoThroughPage(request);
          if (answer?.value) return answer.value;
          throw error;
        }
      });
    }

    // WebView2 liefert bei create() kein Tab-Objekt zurück, obwohl der Tab entsteht. Manche Erweiterungen merken sich
    // tab.id, um danach in genau diesen Tab zu schreiben (Anmeldung im Postfach) – ohne ID bliebe die Seite leer
    async function openTab(create, props) {
      const { windowId, ...rest } = props || {}; // unsere Nummer kennt WebView2 nicht
      const url = rest.url && new URL(rest.url, root).href; // wie Chromium: nicht ab dem Ordner der Seite
      const isActive = rest.active !== false;
      // Die Bitte an Echo muss hinaus, bevor hier irgendetwas wartet: Viele Popups schließen sich gleich nach dem Aufruf
      const request = { type: 'create', url, active: isActive };
      // Anderes öffnet Echo nicht (about:blank, data:), und so lange Nachrichten liest es nicht (Views/ExtensionView.xaml.cs)
      const opensInEcho = !url || (/^https?:/.test(url) || url.startsWith(root)) && url.length < 60000;
      const ask = async () => opensInEcho ? askEchoThroughPage(request) : { value: false };
      const asked = isPage ? ask() : undefined;
      const before = new Set((await call(query, {})).map(tab => tab.id));
      // Von Adresse und Tabwechsel weiß WebView2 in diesem Augenblick oft noch nichts
      const asCreated = async tab => ({
        ...await asChromeWould(tab), ...(url && tab.url !== url ? { pendingUrl: url } : {}), active: isActive, highlighted: isActive, selected: isActive
      });

      // Unter dieser Nummer kennt WebView2 den neuen Tab
      const answer = await (asked || ask()), number = answer?.value;
      if (isPage && number === false) throw new Error(`Cannot open ${url}`);
      if (!isPage && typeof number !== 'number') {
        // Die Seite ist weg, bevor die Nummer da war. Den Tab kann es trotzdem geben – dann keinen zweiten
        let isOpen = false;
        for (let i = 0; answer && number === undefined && !isOpen && i < 10; i++) {
          if (i > 0) await sleep(100);
          isOpen = (await call(query, {})).some(tab => !before.has(tab.id) && (!url || [tab.url, tab.pendingUrl].includes(url) || tab.url === undefined));
        }
        const created = isOpen ? undefined : await call(create, rest);
        if (created?.id !== undefined) return asCreated(created);
      }
      for (let i = 0; i < (number === false ? 15 : 50); i++) {
        const all = await call(query, {}), fresh = all.filter(tab => !before.has(tab.id));
        const match = all.find(tab => tab.windowId === number) || fresh.find(tab => url && (tab.pendingUrl === url || tab.url === url)) ||
          (i > 4 ? fresh[fresh.length - 1] : undefined);
        if (match) return asCreated(match);
        await sleep(100);
      }
      if (number === false) throw new Error(`Cannot open ${url}`);
    }

    if (tabs.create) {
      const create = original(tabs, 'create');
      replace(tabs, 'create', async ([props]) => openTab(create, props));

      // Chromium zeigte die Einstellungsseite in einem nackten Fenster außerhalb von Echo
      const options = manifest.options_ui?.page || manifest.options_page;
      if (options) replace(api.runtime, 'openOptionsPage', async () => { await tabs.create({ url: api.runtime.getURL(options) }); });
    }

    /* ---------- chrome.windows ---------- */

    if (windows) {
      const describe = async (w, isCurrent, options) => {
        const info = await call(getWindow, w.active ? w.realId : w.id, {}).catch(() => ({}));
        return { ...info, id: w.id, type: 'normal', focused: isCurrent, ...(options?.populate ? { tabs: w.tabs } : {}) };
      };
      replace(windows, 'getCurrent', async ([options]) => {
        const list = await echoWindows();
        return list[0] && describe(list[0], list[0] === lastFocused(list), options);
      });
      replace(windows, 'getLastFocused', async ([options]) => {
        const w = lastFocused(await echoWindows());
        return w && describe(w, true, options);
      });
      replace(windows, 'getAll', async ([options]) => {
        if (options?.windowTypes && !options.windowTypes.includes('normal')) return [];
        const list = await echoWindows(), last = lastFocused(list);
        return Promise.all(list.map(w => describe(w, w === last, options)));
      });
      replace(windows, 'get', async ([id, options]) => {
        const list = await echoWindows(), w = findWindow(list, id);
        return w ? describe(w, w.realId === lastFocused(list)?.realId, options) : call(getWindow, id, options || {});
      });
      // Fenster öffnet Echo als Tabs. Zurück kommt nur, was neu ist: Erweiterungen schließen oder beschreiben tabs[0]
      if (windows.create) {
        const createTab = tabs.create, createWindow = original(windows, 'create');
        replace(windows, 'create', async ([props]) => {
          const { url, tabId, incognito, focused, type } = props || {};
          if (tabId !== undefined || incognito) return call(createWindow, props); // geht nur, wenn WebView2 es kann
          const isFocused = focused !== false;
          const opened = (await Promise.all([url].flat().map((address, i) => createTab({ url: address, active: isFocused && i === 0 })))).filter(Boolean);
          if (opened.length === 0) return undefined;
          // Die Nummer, unter der WebView2 den Tab kennt: Mit ihr schließt windows.remove() genau diesen
          const id = (await call(getTab, opened[0].id)).windowId;
          openedWindows.add(id);
          return {
            id, type: type || 'normal', state: 'normal', focused: isFocused, incognito: opened[0].incognito === true, alwaysOnTop: false,
            tabs: asWindow(opened, opened[0], id).tabs
          };
        });
      }
      if (windows.update) {
        const update = original(windows, 'update');
        replace(windows, 'update', async ([id, changes]) => {
          const w = findWindow(await echoWindows(), id);
          return call(update, w ? w.realId : id, changes || {});
        });
      }
    }

    /* ---------- Ereignisse ---------- */

    // Den Tab so zeigen wie bei query(): In WebView2 hieße es bei jedem "active", auch bei Popups – die in Chrome keine
    // Tabs sind. Der Reihe nach: Sonst überholte "complete" manchmal "loading"
    for (const [name, position] of [['onUpdated', 2], ['onCreated', 0]]) {
      const event = tabs[name];
      if (!event) continue;
      const add = original(event, 'addListener'), remove = original(event, 'removeListener');
      const wrappers = new Map();
      let queue = Promise.resolve();
      const deliver = async (listener, args) => {
        const tab = args[position];
        if (isOwnManifest(tab) || (await currentState())?.hidden.includes(tab.windowId)) return;
        const shown = (await echoWindows()).flatMap(w => w.tabs).find(t => t.id === tab.id);
        args[position] = shown || { ...tab, active: false, highlighted: false, selected: false };
        if (wrappers.has(listener)) listener(...args); // inzwischen abgemeldet?
      };
      event.addListener = (listener, ...rest) => {
        if (wrappers.has(listener)) return; // wie Chrome: dieselbe Funktion nur einmal
        const wrapper = (...args) => { queue = queue.then(() => deliver(listener, args)).catch(error => console.error(error)); };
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
      let lastActive = new Map(), wasGuess = false, isWatching = false; // vorderer Tab je Fenster
      const check = async silent => {
        // Je Echo-Fenster zählt nur, was wirklich vorne ist – nicht der Tab, der hinter einem eigenen Fenster als aktiv gilt
        const list = (await echoWindows()).filter(w => w.isFront);
        // Eine geratene Fensternummer sagt nichts darüber, was in dem Fenster vorher vorne war
        const before = wasGuess ? new Map() : lastActive, wasActive = new Set(lastActive.values());
        wasGuess = Boolean(list[0]?.isGuess);
        lastActive = new Map(list.map(w => [w.echoId, w.active?.id]));
        if (silent === true) return;
        for (const w of list) {
          // Ein Fenster, von dem hier noch nichts bekannt war (eben aufgewacht, Popup eben geöffnet): Dort ist nichts
          // geschehen, außer es ist das aktuelle
          if (!w.active || wasActive.has(w.active.id) || (!before.has(w.echoId) && w !== list[0])) continue;
          for (const listener of [...listeners]) listener({ tabId: w.active.id, windowId: w.id });
        }
      };

      if (isPage) {
        check(true);
        onTabsChanged.push(() => check());
      }
      event.addListener = listener => {
        if (!isWatching && !isPage) {
          isWatching = true;
          onTabsChanged.push(() => check());
          add(() => check());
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
