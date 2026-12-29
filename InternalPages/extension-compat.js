// Von Echo-Browser eingefügt. Für Erweiterungen ist in WebView2 jeder Tab ein eigenes Fenster, auch ihr eigenes Popup.
// "Der aktive Tab im aktuellen Fenster" wäre deshalb das Popup selbst. Diese Schicht zeigt der Erweiterung Echos Tabs so,
// wie Chrome es täte. Sie läuft vor dem Code der Erweiterung: im Hintergrund (Service Worker) und in Popup und Seitenleiste.
(() => {
  if (!location.protocol.startsWith('chrome-extension')) return; // eingebettete Webseiten im Popup gehen Echo nichts an

  const namespaces = [self.chrome, self.browser].filter(n => n && n.tabs && !n.tabs.__echoCompat);
  for (const api of new Set(namespaces)) install(api);

  function install(api) {
    const tabs = api.tabs, windows = api.windows;
    const original = (owner, name) => owner[name].bind(owner);
    const query = original(tabs, 'query'), getWindow = windows && original(windows, 'get'), getWindows = windows && original(windows, 'getAll');
    const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));

    // Echo legt in Popup und Seitenleiste den genauen Stand ab: { windows: [{ active, ids: [...] }], hidden: [...] } – das
    // aktuelle Fenster zuerst. Die Nummern sind die "Fenster" der einzelnen Tabs, hidden sind Popups von Erweiterungen.
    // Im Hintergrund gibt es ihn nicht.
    const hostState = () => {
      try { return self.__echoTabs || top.__echoTabs; } catch { return self.__echoTabs; }
    };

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

    // Liefert [{ tabs: [...], active }], das aktuelle Fenster zuerst; die Tabs mit den Angaben, die Chrome gäbe
    async function echoWindows() {
      const all = await call(query, {});
      const state = hostState();
      if (state) {
        const byWindow = new Map(all.map(tab => [tab.windowId, tab]));
        const lists = state.windows.map(w => w.ids.map(id => byWindow.get(id)).filter(Boolean));
        // Eben erst entstandene oder schlafende Tabs kennt der Stand noch nicht
        const known = new Set([...state.hidden, ...state.windows.flatMap(w => w.ids)]);
        lists[0]?.push(...all.filter(tab => !known.has(tab.windowId)));
        return lists.map((list, i) => arrange(list, state.windows[i].active)).filter(w => w.tabs.length > 0);
      }

      // Im Hintergrund: Der Tab, der zuletzt vorne war, ist der aktive. Eigene Seiten der Erweiterung sind meist ihr Popup
      const own = api.runtime.getURL('');
      const pages = all.filter(tab => !(tab.url || tab.pendingUrl || '').startsWith(own));
      const list = pages.length > 0 ? pages : all;
      // Der Fokus geht vor: Ein im Hintergrund geöffneter Tab gilt beim Entstehen als gerade benutzt
      const focused = windows ? (await call(getWindows, {})).find(w => w.focused)?.id : undefined;
      const active = list.find(tab => tab.windowId === focused) ||
        list.reduce((best, tab) => !best || (tab.lastAccessed || 0) > (best.lastAccessed || 0) ? tab : best, null);
      return active ? [arrange(list, active.windowId)] : [];
    }

    function arrange(list, activeWindowId) {
      const result = list.map((tab, index) => {
        const isActive = tab.windowId === activeWindowId;
        return { ...tab, index, active: isActive, highlighted: isActive, selected: isActive };
      });
      return { tabs: result, active: result.find(tab => tab.active) || null };
    }

    const activeTab = async () => (await echoWindows())[0]?.active || null;

    /* ---------- chrome.tabs ---------- */

    replace(tabs, 'query', async ([info]) => {
      const { active, highlighted, currentWindow, lastFocusedWindow, windowId, windowType, index, ...rest } = info || {};
      const matching = new Set((await call(query, rest)).map(tab => tab.id));
      const list = await echoWindows();
      if (windowType && windowType !== 'normal') return [];

      const isCurrent = currentWindow ?? lastFocusedWindow;
      const NONE = -1, CURRENT = -2;
      return list
        .filter((w, i) => isCurrent === undefined || isCurrent === (i === 0))
        .filter((w, i) => windowId === undefined || windowId === NONE ||
          (windowId === CURRENT ? w === list[0] : w.tabs.some(tab => tab.windowId === windowId)))
        .flatMap(w => w.tabs)
        .filter(tab => matching.has(tab.id) &&
          (active === undefined || tab.active === active) &&
          (highlighted === undefined || tab.highlighted === highlighted) &&
          (index === undefined || tab.index === index));
    });

    const getTab = original(tabs, 'get');
    replace(tabs, 'get', async ([id]) => {
      const tab = await call(getTab, id);
      return (await echoWindows()).flatMap(w => w.tabs).find(t => t.id === id) || tab;
    });

    // Ein Popup ist in Chrome kein Tab – daran erkennen Erweiterungen, wo ihre Seite gerade läuft
    if (hostState()) replace(tabs, 'getCurrent', async () => undefined);

    // Ohne Tab-Nummer meinen diese Funktionen den aktiven Tab, hier also nicht das Popup
    for (const name of ['update', 'reload', 'goBack', 'goForward', 'setZoom', 'getZoom', 'setZoomSettings', 'getZoomSettings',
      'detectLanguage', 'executeScript', 'insertCSS', 'removeCSS']) {
      if (!tabs[name]) continue;
      const run = original(tabs, name);
      replace(tabs, name, async args => {
        if (typeof args[0] !== 'number') {
          const target = await activeTab();
          if (target) args = [target.id, ...(args[0] == null ? args.slice(1) : args)];
        }
        const result = await call(run, ...args);
        // WebView2 liefert bei update() kein Tab-Objekt zurück
        return name === 'update' && result?.id === undefined && typeof args[0] === 'number' ? call(getTab, args[0]) : result;
      });
    }

    if (tabs.captureVisibleTab) {
      const capture = original(tabs, 'captureVisibleTab');
      replace(tabs, 'captureVisibleTab', async args => {
        const hasWindow = typeof args[0] === 'number';
        const options = (hasWindow || args[0] == null ? args[1] : args[0]) || {};
        const list = await echoWindows();
        const target = (hasWindow && list.find(w => w.tabs.some(tab => tab.windowId === args[0]))) || list[0];
        return call(capture, target?.active ? target.active.windowId : args[0], options);
      });
    }

    // WebView2 liefert bei create() kein Tab-Objekt zurück, obwohl der Tab entsteht. Manche Erweiterungen merken sich
    // tab.id, um danach in genau diesen Tab zu schreiben (Anmeldung im Postfach) – ohne ID bliebe die Seite leer
    if (tabs.create) {
      const create = original(tabs, 'create');
      replace(tabs, 'create', async ([props]) => {
        const before = new Set((await call(query, {})).map(tab => tab.id));
        const created = await call(create, props || {});
        if (created?.id !== undefined) return created;
        for (let i = 0; i < 50; i++) {
          const fresh = (await call(query, {})).filter(tab => !before.has(tab.id));
          if (fresh.length > 0) {
            const url = props?.url;
            return fresh.find(tab => url && (tab.pendingUrl === url || tab.url === url)) || fresh[fresh.length - 1];
          }
          await sleep(100);
        }
      });
    }

    /* ---------- chrome.windows ---------- */

    if (windows) {
      const describe = async (w, isCurrent, options) => {
        const id = (w.active || w.tabs[0]).windowId;
        const info = await call(getWindow, id, {});
        return { ...info, id, type: 'normal', focused: isCurrent, ...(options?.populate ? { tabs: w.tabs } : {}) };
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
        const list = await echoWindows();
        const w = id === -2 ? list[0] : list.find(x => x.tabs.some(tab => tab.windowId === id));
        return w ? describe(w, w === list[0], options) : call(getWindow, id, options || {});
      });
    }

    /* ---------- Tabwechsel melden ---------- */

    // WebView2 meldet onActivated auch für Popups und beim Entstehen eines Hintergrund-Tabs, beim Wechsel zwischen zwei
    // sichtbaren Seiten dagegen gar nicht. Deshalb bei jedem Anzeichen selbst nachsehen, welcher Tab jetzt vorne ist
    if (tabs.onActivated) {
      const event = tabs.onActivated;
      const addNative = original(event, 'addListener');
      const listeners = new Set();
      let lastActive;
      const check = async () => {
        const tab = await activeTab();
        if (!tab || tab.id === lastActive) return;
        lastActive = tab.id;
        for (const listener of [...listeners]) listener({ tabId: tab.id, windowId: tab.windowId });
      };

      if (hostState()) {
        activeTab().then(tab => { lastActive = tab?.id; });
        const previous = self.__echoTabsChanged;
        self.__echoTabsChanged = () => { previous?.(); check(); };
      }
      event.addListener = listener => {
        // Sofort anmelden: Nur dann weckt das Ereignis einen schlafenden Service Worker
        if (listeners.size === 0 && !hostState()) {
          addNative(check);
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
