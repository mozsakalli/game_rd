import assert from "node:assert/strict";
import { DigitoyClient } from "../dist/core/DigitoyClient.js";
import { DigitoyController } from "../dist/core/controller.js";
import { LoginFlow } from "../dist/core/loginFlow.js";
import { computeEffectiveAmount } from "../dist/core/model.js";
import { createMemoryStorage } from "../dist/core/bootstrap.js";
import { I18n, LANGUAGE_STORAGE_KEY, detectDeviceLocale, formatCompact, formatDuration } from "../dist/core/i18n.js";
import { PrefsStore, PREF_KEYS } from "../dist/core/prefs.js";
import { WsClient } from "../dist/protocol/ws_client.js";
import { BinaryCodec } from "../dist/protocol/codec_core.js";
import { defaultRegistry } from "../dist/protocol/codec.g.js";
import {
  AuthRequestParams,
  CloseReason,
  ConfigKey,
  DevicePlatform,
  Endpoint,
  ErrorCode,
} from "../dist/protocol/models.g.js";

class MockTransport {
  isConnected = false;
  onEvent = null;
  onDisconnected = null;
  connectUrls = [];
  failUrls = new Set();
  failAll = false;
  handlers = new Map();

  async connect(url) {
    this.connectUrls.push(url);
    if (this.failAll || this.failUrls.has(url)) return false;
    this.isConnected = true;
    return true;
  }

  async sendRequest(endpoint, request) {
    const h = this.handlers.get(endpoint);
    return h ? h(request) : null;
  }

  disconnect(reason = CloseReason.Normal) {
    const was = this.isConnected;
    this.isConnected = false;
    if (was) this.onDisconnected?.(reason);
  }

  simulateDrop(reason) {
    this.isConnected = false;
    this.onDisconnected?.(reason);
  }

  simulatePush(payload) {
    this.onEvent?.(payload);
  }
}

const baseCfg = {
  gameId: 7,
  remoteUrl: "https://api.digitoy.co",
  appVersion: "1.2.0",
  platform: DevicePlatform.Android,
  deviceKey: "DK-123",
  deviceKeyMethod: "widevine",
};

// 1) HTTP GameSettings bootstrap + seed/gateway yazimi + cache + force update kontrolu
{
  const storage = createMemoryStorage();
  const tr = new MockTransport();
  const fetched = [];
  let callNo = 0;

  const fetchFn = async (url) => {
    fetched.push(url);
    callNo++;
    if (callNo === 1) {
      return {
        ok: true,
        status: 200,
        text: async () => JSON.stringify({
          version: 10,
          serverTime: Date.now() + 6000,
          gateways: ["gw1.digitoy.co", "gw2.digitoy.co"],
          seeds: ["https://seed1.digitoy.co"],
          settings: { android_force_version: "1.5.0", maintenance: false, policy_version: 2 },
        }),
      };
    }
    if (callNo === 2) {
      assert.ok(url.includes("version=10"));
      return {
        ok: true,
        status: 200,
        text: async () => JSON.stringify({ version: 10, settings: null, gateways: [], seeds: [] }),
      };
    }
    assert.ok(url.includes("version=0"));
    return {
      ok: true,
      status: 200,
      text: async () => JSON.stringify({ version: 1, settings: { maintenance: false }, gateways: [], seeds: [] }),
    };
  };

  const client = DigitoyClient.setup({ config: baseCfg, transport: tr, storage, fetchFn, settingsRetryDelayMs: 5 });
  assert.strictEqual(DigitoyClient.instance, client);
  const r1 = await client.bootstrap();
  assert.equal(r1.ok, true);
  assert.equal(r1.fromCache, false);
  assert.equal(client.checkUpdate(), "force");
  assert.deepEqual([...client.ring.gateways], ["gw1.digitoy.co", "gw2.digitoy.co"]);
  assert.ok(client.serverTimeOffsetMs > 4000);

  const r2 = await client.bootstrap();
  assert.equal(r2.ok, true);
  assert.equal(r2.fromCache, true);
  assert.ok(fetched[1].startsWith("https://seed1.digitoy.co/api/config/7/settings"));
  assert.equal(client.settings?.android_force_version, "1.5.0");

  // setServer -> eski seed/gateway/cache temizlenir, yeni URL'den version=0 ile ceker
  client.setServer("https://test-node.digitoy.co");
  assert.equal(client.ring.gateways.length, 0);
  const r3 = await client.bootstrap();
  assert.equal(r3.ok, true);
  assert.ok(fetched[2].startsWith("https://test-node.digitoy.co/api/config/7/settings?version=0"));
  DigitoyClient.reset();
}

// 2) Gateway hop + AccountConflict -> resolveConflict(keepPlayerId) -> LoadSession + Controller + TableState gate
{
  const storage = createMemoryStorage();
  const tr = new MockTransport();
  tr.failUrls.add("ws://gw1.digitoy.co/api/websocket/connect");

  const pushes = [];
  const tableUpdates = [];
  let sessionReadyCount = 0;

  class TestController extends DigitoyController {
    onSessionReady() { sessionReadyCount++; }
    onTableChanged(table) { tableUpdates.push(table); }
    onPush(payload) { pushes.push(payload); }
  }

  const client = DigitoyClient.setup({
    config: baseCfg,
    controller: new TestController(),
    transport: tr,
    storage,
    backoffMs: [10, 10, 10],
    fetchFn: async () => ({ ok: false, status: 500, text: async () => "" }),
  });
  client.ring.apply(["gw1.digitoy.co", "gw2.digitoy.co"], null);

  let authCalls = 0;
  tr.handlers.set(Endpoint.AuthLogin, (req) => {
    authCalls++;
    if (authCalls === 1) {
      assert.equal(req.FbToken, "fb_tok_1");
      assert.equal(req.Token, null);
      return {
        $type: "AuthResult",
        Ok: false,
        Error: ErrorCode.AccountConflict,
        Current: { $type: "AccountSummary", PlayerId: 10n, Nick: "Guest10" },
        Target: { $type: "AccountSummary", PlayerId: 20n, Nick: "Ozgur", FacebookId: 999n },
      };
    }
    if (authCalls === 2) {
      assert.equal(req.FbToken, "fb_tok_1");
      assert.equal(req.Params?.[AuthRequestParams.Keep], "20");
      // Gercek wire cevabi: Ok alani read-only oldugu icin undefined, basari Error: null ile anlasilir
      return { $type: "AuthResult", Error: null, PlayerId: 20n, Token: "jwt_20" };
    }
    assert.equal(req.FbToken, null);
    assert.equal(req.Token, "jwt_20");
    assert.equal(req.Params?.[AuthRequestParams.Keep], undefined);
    return { $type: "AuthResult", Error: null, PlayerId: 20n, Token: "jwt_20" };
  });

  let controlReqVer = null;
  tr.handlers.set(Endpoint.ConfigGet, (req) => {
    if (req.Key === ConfigKey.Definitions) {
      return { $type: "ConfigResult", Version: 5n, Definitions: { $type: "EconomyDefinitions", Items: {} } };
    }
    if (req.Key === ConfigKey.Control) {
      controlReqVer = req.Version;
      return { $type: "ConfigResult", Version: -42n, Json: '{"promo":1}' };
    }
    return null;
  });

  const nowSec = BigInt(Math.floor(Date.now() / 1000));
  tr.handlers.set(Endpoint.PlayerGetState, () => ({
    $type: "PlayerState",
    PlayerId: 20n,
    Nick: "Ozgur",
    Inventory: {
      gold: { $type: "InventoryItem", Amount: 5000n },
      energy: { $type: "InventoryItem", Amount: 10n, Rate: 1, Time: nowSec - 5n },
    },
  }));

  const r1 = await client.login("facebook", { fbToken: "fb_tok_1" });
  assert.equal(r1?.Error, ErrorCode.AccountConflict);
  assert.equal(tr.connectUrls[0], "ws://gw1.digitoy.co/api/websocket/connect");
  assert.equal(tr.connectUrls[1], "ws://gw2.digitoy.co/api/websocket/connect");
  assert.equal(client.isSessionReady, false);

  tr.simulatePush({ $type: "TableState", TableId: 99 });
  assert.equal(pushes.length, 0);
  assert.equal(tableUpdates.length, 0);

  const r2 = await client.resolveConflict(20n);
  assert.equal(r2?.Error, null);
  assert.equal(r2?.PlayerId, 20n);
  assert.equal(client.isSessionReady, true);
  assert.equal(client.loginStep, "ready");
  assert.equal(sessionReadyCount, 1);
  assert.equal(client.lastAuthType, "facebook");
  assert.equal(controlReqVer, -1n);
  assert.equal(client.remoteConfig, '{"promo":1}');
  // InventoryItem uzerinde gercek EffectiveAmount getter'i calismali
  assert.equal(client.player?.Inventory?.gold?.EffectiveAmount, 5000n);
  assert.ok((client.player?.Inventory?.energy?.EffectiveAmount ?? 0n) >= 14n);

  tr.simulatePush({ $type: "TableState", TableId: 99 });
  assert.equal(pushes.length, 1);
  assert.equal(tableUpdates.length, 1);
  assert.equal(client.table?.TableId, 99);

  tr.simulateDrop(CloseReason.ProxyShutdown);
  assert.equal(client.connection, "reconnecting");
  assert.equal(client.isSessionReady, false);
  await new Promise((r) => setTimeout(r, 80));
  assert.equal(client.connection, "healthy");
  assert.equal(client.isSessionReady, true);
  assert.equal(authCalls, 3);

  tr.simulateDrop(CloseReason.IdleTimeout);
  assert.equal(client.connection, "killed");
  DigitoyClient.reset();
}

// 3) WsClient liveness: sabit _pingFrame reuse + pong gelince canli, gelmeyince zombi drop
{
  const OrigWS = globalThis.WebSocket;
  const sentFrames = [];
  let lastSocket = null;
  class FakeWS {
    static OPEN = 1;
    readyState = 1;
    binaryType = "arraybuffer";
    constructor() {
      lastSocket = this;
      setTimeout(() => this.onopen?.(), 0);
    }
    send(data) { sentFrames.push(data); }
    close() { this.readyState = 3; }
  }
  globalThis.WebSocket = FakeWS;

  // Test hizi icin kisa zamanlar
  const origIdle = WsClient.PING_IDLE_MS;
  const origPong = WsClient.PONG_TIMEOUT_MS;
  const origTick = WsClient.LIVENESS_TICK_MS;
  Object.defineProperty(WsClient, "PING_IDLE_MS", { value: 30, configurable: true, writable: true });
  Object.defineProperty(WsClient, "PONG_TIMEOUT_MS", { value: 40, configurable: true, writable: true });
  Object.defineProperty(WsClient, "LIVENESS_TICK_MS", { value: 15, configurable: true, writable: true });

  try {
    const ws = new WsClient();
    const dropped = [];
    ws.onDisconnected = (r) => dropped.push(r);

    assert.equal(await ws.connect("ws://fake"), true);
    // Auth oncesi (startLiveness cagrilmadan) hic ping gitmemeli
    await new Promise((r) => setTimeout(r, 50));
    assert.equal(sentFrames.length, 0);

    // Auth onaylandi -> startLiveness baslar
    ws.startLiveness();
    // 1. probeNow -> ping gonderir, sunucu requestId=0 pong doner -> kopmaz
    ws.probeNow(80);
    assert.equal(sentFrames.length, 1);
    const codec = new BinaryCodec(defaultRegistry);
    codec.beginEncoding();
    codec.encodeLong(0n);
    codec.encodeObject(null);
    const pongBuf = codec.getBuffer().slice().buffer;
    lastSocket.onmessage?.({ data: pongBuf });
    assert.equal(dropped.length, 0);

    // 2. probeNow -> pong gelmez -> ayni _pingFrame referansi reuse edilir ve zombi drop olur
    ws.probeNow(35);
    assert.equal(sentFrames.length, 2);
    assert.strictEqual(sentFrames[0], sentFrames[1]);
    await new Promise((r) => setTimeout(r, 80));
    assert.deepEqual(dropped, [CloseReason.Aborted]);
  } finally {
    Object.defineProperty(WsClient, "PING_IDLE_MS", { value: origIdle, configurable: true, writable: true });
    Object.defineProperty(WsClient, "PONG_TIMEOUT_MS", { value: origPong, configurable: true, writable: true });
    Object.defineProperty(WsClient, "LIVENESS_TICK_MS", { value: origTick, configurable: true, writable: true });
    globalThis.WebSocket = OrigWS;
  }
}

// 4) Ilk login soket acilamazsa idle + lastError=NoInternet; oturum sonrasi kopma -> dead -> retryReconnect
{
  const storage = createMemoryStorage();
  const tr = new MockTransport();
  tr.failUrls.add("ws://gw1.digitoy.co/api/websocket/connect");

  const client = DigitoyClient.setup({
    config: baseCfg,
    transport: tr,
    storage,
    backoffMs: [10, 10],
    fetchFn: async () => ({ ok: false, status: 500, text: async () => "" }),
  });
  client.ring.apply(["gw1.digitoy.co"], null);

  // Ilk login basarisiz -> login ekraninda kal (idle + NoInternet, dead degil)
  tr.failAll = true;
  const failRes = await client.login("guest");
  assert.equal(failRes, null);
  assert.equal(client.connection, "idle");
  assert.equal(client.lastError, ErrorCode.NoInternet);

  // Ag duzeldi -> basarili login
  tr.failAll = false;
  tr.failUrls.clear();
  tr.handlers.set(Endpoint.AuthLogin, () => ({ $type: "AuthResult", Error: null, PlayerId: 1n, Token: "t1" }));
  tr.handlers.set(Endpoint.ConfigGet, (req) => req.Key === ConfigKey.Definitions
    ? { $type: "ConfigResult", Version: 1n, Definitions: { $type: "EconomyDefinitions", Items: {} } }
    : { $type: "ConfigResult", Version: -1n, Json: "{}" });
  tr.handlers.set(Endpoint.PlayerGetState, () => ({ $type: "PlayerState", PlayerId: 1n, Nick: "P1" }));

  const okRes = await client.login("guest");
  assert.equal(okRes?.PlayerId, 1n);
  assert.equal(client.connection, "healthy");

  // Oturum acikken koptu ve ag yok -> tum adresler fail -> denemeler biter -> dead
  tr.failAll = true;
  tr.simulateDrop(CloseReason.Aborted);
  assert.equal(client.connection, "reconnecting");
  await new Promise((r) => setTimeout(r, 80));
  assert.equal(client.connection, "dead");
  assert.equal(client.disconnectReason, CloseReason.Aborted);

  // Kullanici "Reconnect" basti (retryReconnect) -> ag duzeldi -> tekrar healthy
  tr.failAll = false;
  client.retryReconnect();
  assert.equal(client.connection, "reconnecting");
  await new Promise((r) => setTimeout(r, 80));
  assert.equal(client.connection, "healthy");
  assert.equal(client.isSessionReady, true);

  // Reconnect sirasinda Banned gelirse dongu aninda killed ile durmali
  let banAuthCalls = 0;
  tr.handlers.set(Endpoint.AuthLogin, () => {
    banAuthCalls++;
    return { $type: "AuthResult", Error: ErrorCode.Banned, Ban: { $type: "BanInfo", Reason: "test" } };
  });
  tr.simulateDrop(CloseReason.Aborted);
  await new Promise((r) => setTimeout(r, 60));
  assert.equal(client.connection, "killed");
  assert.equal(client.lastError, ErrorCode.Banned);
  assert.equal(banAuthCalls, 1);

  DigitoyClient.reset();
}

// 5) Prod-birebir TelemetryLogger: login oncesi HTTP POST (/api/events/{g}, ayni launchId),
//    login sonrasi WS EventExecute("log"), remoteConfig kategori filtresi, 404 disable & 500 retry.
{
  const storage = createMemoryStorage();
  const tr = new MockTransport();
  const wsLogs = [];
  tr.send = (ep, req) => {
    if (ep === Endpoint.EventExecute && req?.EventId === "log") wsLogs.push(req.Source);
    return true;
  };
  let seenAuthLaunchId = null;
  tr.handlers.set(Endpoint.AuthLogin, (req) => {
    seenAuthLaunchId = req.Params?.launchId;
    return { $type: "AuthResult", Error: null, PlayerId: 5n, Token: "t5" };
  });
  tr.handlers.set(Endpoint.ConfigGet, (req) => req.Key === ConfigKey.Definitions
    ? { $type: "ConfigResult", Version: 1n, Definitions: { $type: "EconomyDefinitions", Items: {} } }
    : { $type: "ConfigResult", Version: -2n, Json: '{"log":"auth,error"}' });
  tr.handlers.set(Endpoint.PlayerGetState, () => ({ $type: "PlayerState", PlayerId: 5n, Nick: "Tel" }));

  const httpPosts = [];
  let postStatus = 500;
  const fetchFn = async (url, init) => {
    if (init?.method === "POST") {
      httpPosts.push({ url, body: JSON.parse(init.body) });
      return { ok: postStatus === 204, status: postStatus, text: async () => "" };
    }
    return { ok: false, status: 500, text: async () => "" };
  };

  const client = new DigitoyClient({
    config: baseCfg,
    transport: tr,
    storage,
    fetchFn,
    telemetryFirstFlushMs: 15,
    telemetryFlushIntervalMs: 20,
  });

  // 500 gelince kayitlar kuyrukta kalir
  client.log.flush();
  await new Promise((r) => setTimeout(r, 15));
  assert.equal(httpPosts.length, 1);
  assert.equal(httpPosts[0].url, "https://api.digitoy.co/api/events/7");
  assert.equal(httpPosts[0].body.launchId, client.log.launchId);
  assert.equal(httpPosts[0].body.events[0].id, "app_open");
  assert.ok(client.log.pending >= 1);

  // 204 gelince kuyruk bosalir
  postStatus = 204;
  client.log.flush();
  await new Promise((r) => setTimeout(r, 15));
  assert.equal(client.log.pending, 0);

  // Login -> ayni launchId AuthRequest.Params'a gider, Control '{"log":"auth,error"}' yuklenir
  await client.login("guest");
  assert.equal(seenAuthLaunchId, client.log.launchId);
  // Authenticated iken WS EventExecute("log") gider; "ui" filtrelenir, "error" gecer
  wsLogs.length = 0;
  client.log.write("ui", "click_store");
  client.log.write("error", "crash_test", "boom");
  assert.deepEqual(wsLogs, ["error:crash_test:boom"]);

  // 404 gelince devre disi kalir
  client.logout();
  postStatus = 404;
  client.log.setAllowedCategories(null);
  client.log.write("net", "probe");
  client.log.flush();
  await new Promise((r) => setTimeout(r, 45));
  assert.equal(client.log.isDisabled, true);
  assert.equal(client.log.pending, 0);

  client.dispose();
}

// 6) client.i18n ("language" storage key + navigator.language + onLocaleChanged) + formatCompact + formatDuration + EffectiveAmount + syncServerTime
{
  const langStorage = createMemoryStorage();
  const origNavDesc = Object.getOwnPropertyDescriptor(globalThis, "navigator");
  Object.defineProperty(globalThis, "navigator", {
    value: { language: "tr-TR", languages: ["tr-TR"] },
    configurable: true,
    writable: true,
  });
  try {
    // Ilk acilis: storage bos -> cihaz dilinden ("tr-TR" -> "tr") baslar
    assert.equal(detectDeviceLocale(), "tr");
    const localeChanges = [];
    class LocaleController extends DigitoyController {
      onLocaleChanged(lang) { localeChanges.push(lang); }
    }
    const c1 = DigitoyClient.setup({
      config: baseCfg,
      controller: new LocaleController(),
      transport: new MockTransport(),
      storage: langStorage,
    });
    assert.equal(c1.i18n.locale, "tr");
    // Core bos sozlukle baslar; oyun kendi metinlerini register eder
    c1.i18n.register("en", { "net.attempt": "Attempt {0}/{1}", "err.no_internet": "No internet." });
    c1.i18n.register("tr", {
      "net.attempt": "Deneme {0}/{1}",
      "err.no_internet": "İnternet yok.",
      "game.hello": "Merhaba {name}",
    });
    assert.equal(c1.i18n.t("net.attempt", [2, 4]), "Deneme 2/4");
    assert.equal(c1.i18n.errorText(ErrorCode.NoInternet), "İnternet yok.");
    assert.equal(c1.i18n.t("game.hello", { name: "Ozgur" }), "Merhaba Ozgur");

    // Oyuncu dil degistirdi -> "language" key'ine kaydedilir, controller.onLocaleChanged tetiklenir
    c1.i18n.setLocale("en");
    assert.equal(langStorage.getItem(LANGUAGE_STORAGE_KEY), "en");
    assert.deepEqual(localeChanges, ["en"]);
    assert.equal(c1.i18n.t("net.attempt", [2, 4]), "Attempt 2/4");

    const c2 = DigitoyClient.setup({ config: baseCfg, transport: new MockTransport(), storage: langStorage });
    assert.equal(c2.i18n.locale, "en");
    DigitoyClient.reset();
  } finally {
    if (origNavDesc) Object.defineProperty(globalThis, "navigator", origNavDesc);
    else delete globalThis.navigator;
  }

  assert.equal(formatCompact(950n), "950");
  assert.equal(formatCompact(50_000n), "50K");
  assert.equal(formatCompact(1_250_000n), "1.25M");
  assert.equal(formatDuration(135_000), "02:15");
  assert.equal(formatDuration(90_000_000), "1d 1h");

  // InventoryItem.EffectiveAmount (computed: Rate != 0 && Time != 0)
  assert.equal(computeEffectiveAmount({ Amount: 100n, Rate: 0, Time: 1000n }, 1050), 100n);
  assert.equal(computeEffectiveAmount({ Amount: 100n, Rate: 2, Time: 1000n }, 1050), 200n);
  assert.equal(computeEffectiveAmount({ Amount: 10n, Rate: -1, Time: 1000n }, 1050), 0n);

  // DigitoyClient.syncServerTime: hem Unix saniye (PlayerState.ServerTime) hem milisaniye dogru normalize edilmeli
  const c = new DigitoyClient({ config: baseCfg, transport: new MockTransport(), storage: createMemoryStorage() });
  const nowSec = Math.floor(Date.now() / 1000) + 120;
  c.syncServerTime(BigInt(nowSec));
  assert.ok(Math.abs(c.serverNow() - nowSec * 1000) < 2000);
  const nowMs = Date.now() - 60_000;
  c.syncServerTime(BigInt(nowMs));
  assert.ok(Math.abs(c.serverNow() - nowMs) < 2000);
  c.dispose();
}

// 7) client.prefs + Inventory + Event/Leaderboard queries + TableState delta merge
{
  const ps = createMemoryStorage();
  const tr = new MockTransport();
  tr.isConnected = true;
  tr.handlers.set(Endpoint.LeaderboardGet, (req) => {
    assert.equal(req.Id, "weekly");
    return { $type: "LeaderboardResult", MyRank: 3, TotalPlayers: 100, Players: [] };
  });
  const c = DigitoyClient.setup({ config: baseCfg, transport: tr, storage: ps });
  assert.equal(c.prefs.music, true);
  assert.equal(c.prefs.toggle("music"), false);
  assert.equal(ps.getItem(PREF_KEYS.music), "0");
  const prefs2 = new PrefsStore(ps);
  assert.equal(prefs2.music, false);
  const nowSec = BigInt(Math.floor(Date.now() / 1000));
  c.definitions = {
    Version: 1n,
    Items: {
      chip: { Id: "chip", Tags: ["main", "currency"] },
      gem: { Id: "gem", Tags: ["currency"] },
      av_1: { Id: "av_1", Tags: ["avatar"] },
      av_2: { Id: "av_2", Tags: ["avatar"] },
      daily_ticket: { Id: "daily_ticket", Tags: ["ticket"] },
    },
    Events: {
      lobby_2: { Tags: ["lobby"], MetaData: { Title: "PROS" }, Params: { id: "2", entry: "5000" } },
      lobby_1: { Tags: ["lobby"], MetaData: { Title: "NEWBIES" }, Params: { id: "1", entry: "1000" } },
      daily_bonus: { Tags: ["bonus"], Cost: [] },
    },
    Leaderboards: {
      weekly: { ScoreKey: "trophy" },
    },
  };
  c.player = {
    $type: "PlayerState",
    PlayerId: 10n,
    Inventory: {
      chip: { $type: "InventoryItem", Amount: 25_000n },
      gem: { $type: "InventoryItem", Amount: 40n },
      av_1: { $type: "InventoryItem", Amount: 1n },
      av_2: { $type: "InventoryItem", Amount: 0n },
      daily_ticket: { $type: "InventoryItem", Amount: 3n, ResetTime: nowSec - 10n },
    },
  };

  // Inventory: mainCurrency dinamik tag ("main"+"currency") -> "chip", balance -> 25000n, ResetTime dolan item -> 0n
  assert.equal(c.inventory.mainCurrency, "chip");
  assert.equal(c.inventory.balance, 25_000n);
  assert.equal(c.inventory.get("gem"), 40n);
  assert.equal(c.inventory.has("av_1"), true);
  assert.equal(c.inventory.has("av_2"), false);
  assert.equal(c.inventory.get("daily_ticket"), 0n);
  assert.equal(c.inventory.getDefsByTag("currency").length, 2);
  assert.equal(c.inventory.getOwnedByTag("avatar").length, 1);
  assert.equal(c.inventory.getOwnedByTag("avatar")[0].id, "av_1");

  // Generic tag bazli event ve leaderboard sorgulari
  const lobbyEvents = c.getEventsByTag("lobby");
  assert.equal(lobbyEvents.length, 2);
  const lbs = c.leaderboards;
  assert.equal(lbs.length, 1);
  assert.equal(lbs[0].Id, "weekly");

  const lbRes = await c.getLeaderboard("weekly", 20, 3);
  assert.equal(lbRes?.MyRank, 3);

  // DigitoyClient.applyTableState delta merge + TableId=0 clear
  c.applyTableState({
    $type: "TableState",
    TableId: 42,
    Phase: 4,
    TurnOwner: 0,
    DeckCount: 31,
    Players: new Map([
      [0, { $type: "SeatPreview", PlayerId: 10n, Nick: "Me", Hand: [0, 1, 2], Position: 0 }],
      [1, { $type: "SeatPreview", PlayerId: 20n, Nick: "Opp", Position: 1 }],
    ]),
  });
  assert.equal(c.table?.TableId, 42);
  assert.equal(c.table?.Players?.get(0)?.Hand?.length, 3);
  // Delta: yalniz TurnOwner + seat 0 LastMove geldi -> mevcut Hand ve Nick korunmali
  c.applyTableState({
    $type: "TableState",
    TurnOwner: 1,
    DeckCount: 30,
    Players: new Map([[0, { $type: "SeatPreview", LastMove: 702 }]]),
  });
  assert.equal(c.table?.TableId, 42);
  assert.equal(c.table?.TurnOwner, 1);
  assert.equal(c.table?.Players?.get(0)?.Nick, "Me");
  assert.equal(c.table?.Players?.get(0)?.Hand?.length, 3);
  assert.equal(c.table?.Players?.get(0)?.LastMove, 702);
  // TableId: 0 -> masadan cikildi
  c.applyTableState({ $type: "TableState", TableId: 0 });
  assert.equal(c.table, null);
  DigitoyClient.reset();
}

// 8) LoginFlow (UI-bagimsiz): maintenance -> soft_update -> skip -> login -> conflict -> resolve -> ready
{
  const storage = createMemoryStorage();
  const tr = new MockTransport();
  let mode = "maintenance";
  const fetchFn = async () => ({
    ok: true,
    status: 200,
    text: async () => JSON.stringify({
      version: 1,
      gateways: ["gw1.digitoy.co"],
      settings: mode === "maintenance"
        ? { maintenance: true }
        : { maintenance: false, android_soft_version: "1.3.0" },
    }),
  });

  let authStep = 0;
  tr.handlers.set(Endpoint.AuthLogin, () => {
    authStep++;
    if (authStep === 1) {
      return {
        $type: "AuthResult",
        Error: ErrorCode.AccountConflict,
        Current: { $type: "AccountSummary", PlayerId: 1n, Nick: "A" },
        Target: { $type: "AccountSummary", PlayerId: 2n, Nick: "B" },
      };
    }
    return { $type: "AuthResult", Error: null, PlayerId: 2n, Token: "tok2" };
  });
  tr.handlers.set(Endpoint.ConfigGet, (req) => req.Key === ConfigKey.Definitions
    ? { $type: "ConfigResult", Version: 1n, Definitions: { $type: "EconomyDefinitions", Items: {} } }
    : { $type: "ConfigResult", Version: -1n, Json: "{}" });
  tr.handlers.set(Endpoint.PlayerGetState, () => ({ $type: "PlayerState", PlayerId: 2n, Nick: "B" }));

  DigitoyClient.setup({ config: baseCfg, transport: tr, storage, fetchFn, settingsRetryDelayMs: 5 });

  const steps = [];
  const flow = new LoginFlow(() => steps.push(flow.step));

  await flow.start();
  assert.equal(flow.step, "maintenance");

  mode = "soft";
  await flow.retry();
  assert.equal(flow.step, "soft_update");

  await flow.skipSoftUpdate();
  assert.equal(flow.step, "login");

  await flow.loginFacebook("fb1");
  assert.equal(flow.step, "conflict");
  assert.equal(flow.conflict?.target?.PlayerId, 2n);

  await flow.resolveConflict(2n);
  assert.equal(flow.step, "ready");
  assert.ok(steps.includes("booting") && steps.includes("ready"));
  DigitoyClient.reset();
}

console.log("[common/core] PASS (singleton, controller, loginFlow, settings, gateway, conflict, loadSession, reconnect, liveness, telemetry, i18n, prefs, lobby, table)");
