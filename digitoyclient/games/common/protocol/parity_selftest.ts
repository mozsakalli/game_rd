// C# M.Codec <-> TS BinaryCodec bayt-bayt parite testi (digitoyclient --selftest tarafindan cagrilir).
import { BinaryCodec, defaultRegistry, Endpoint, GameAction, TablePhase } from "./index.js";
import type { AuthRequest, GameActionRequest, TableState } from "./index.js";

function b64ToBytes(b64: string): Uint8Array {
  const lut = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
  const clean = b64.replace(/=+$/, "");
  const out = new Uint8Array((clean.length * 3) >> 2);
  let p = 0;
  for (let i = 0; i < clean.length; i += 4) {
    const a = lut.indexOf(clean[i]);
    const b = lut.indexOf(clean[i + 1]);
    const c = i + 2 < clean.length ? lut.indexOf(clean[i + 2]) : 0;
    const d = i + 3 < clean.length ? lut.indexOf(clean[i + 3]) : 0;
    out[p++] = (a << 2) | (b >> 4);
    if (i + 2 < clean.length) out[p++] = ((b & 15) << 4) | (c >> 2);
    if (i + 3 < clean.length) out[p++] = ((c & 3) << 6) | d;
  }
  return out;
}

function bytesEqual(a: Uint8Array, b: Uint8Array): boolean {
  if (a.byteLength !== b.byteLength) return false;
  for (let i = 0; i < a.byteLength; i++) if (a[i] !== b[i]) return false;
  return true;
}

declare global {
  // eslint-disable-next-line no-var
  var __parityVectorsJson: string | undefined;
  // eslint-disable-next-line no-var
  var __parityResult: string | undefined;
}

export function runParitySelfTest(vectorsJson: string): string {
  const vecs = JSON.parse(vectorsJson) as Record<string, string>;
  const codec = new BinaryCodec(defaultRegistry);

  // 1) AuthRequest frame: [reqId=42][endpoint=AuthLogin][AuthRequest]
  const authBytes = b64ToBytes(vecs.authRequestFrame);
  codec.beginDecoding(authBytes);
  const authReqId = codec.tryDecodeLong();
  const authEp = Number(codec.tryDecodeLong());
  const authObj = codec.decodeObject() as AuthRequest | null;
  if (authReqId !== 42n || authEp !== Endpoint.AuthLogin || !authObj || authObj.$type !== "AuthRequest")
    return "FAIL:auth_header";
  if (authObj.GameId !== 7 || authObj.Token !== "tok_abc_123" || authObj.Params?.deviceKey !== "23D567D5-B88A-813F-6DB7-111BDFF0EFFB")
    return "FAIL:auth_fields";
  const authRe = codec.encodeRequest(42n, Endpoint.AuthLogin, authObj);
  if (!bytesEqual(authBytes, authRe)) return "FAIL:auth_roundtrip";

  // 2) GameActionRequest: long? (>2^53 BigInt) + null Bet + List<long>
  const actBytes = b64ToBytes(vecs.gameActionRequestFrame);
  codec.beginDecoding(actBytes);
  const actReqId = codec.tryDecodeLong();
  const actEp = Number(codec.tryDecodeLong());
  const actObj = codec.decodeObject() as GameActionRequest | null;
  if (actReqId !== 1001n || actEp !== Endpoint.TableAction || !actObj || actObj.$type !== "GameActionRequest")
    return "FAIL:act_header";
  if (actObj.PlayerId !== 9007199254740999n || actObj.TableId !== 123456 || actObj.Bet !== null || actObj.Action !== GameAction.Discard)
    return "FAIL:act_fields";
  if (!actObj.Params || actObj.Params.length !== 3 || actObj.Params[1] !== -50000n || actObj.Params[2] !== 4611686018427387904n)
    return "FAIL:act_params";
  const actRe = codec.encodeRequest(1001n, Endpoint.TableAction, actObj);
  if (!bytesEqual(actBytes, actRe)) return "FAIL:act_roundtrip";

  // 3) TableState push (ham + ZOBJ sikistirilmis)
  const expectedFlags = (1n << 40n) | 256n | 512n;
  for (const key of ["tableStatePush", "tableStatePushZ"] as const) {
    const raw = b64ToBytes(vecs[key]);
    const { requestId, payload } = codec.decodePacket(raw);
    const ts = payload as TableState | null;
    if (requestId !== -1n || !ts || ts.$type !== "TableState") return "FAIL:" + key + "_header";
    if (ts.TableId !== 123456 || ts.Phase !== TablePhase.Playing || ts.Flags !== expectedFlags || ts.Bet !== 500000n)
      return "FAIL:" + key + "_scalars";
    const seat0 = ts.Players?.get(0);
    if (!seat0 || seat0.PlayerId !== 9007199254740999n || seat0.Nick !== "Ozgur" || seat0.Hand?.length !== 4)
      return "FAIL:" + key + "_players";
    const disc = ts.Discards?.get(-1);
    if (!disc || disc.length !== 3 || disc[2] !== 33) return "FAIL:" + key + "_discards";
    if (ts.PluginState?.bigFlag !== (1n << 55n) + 7n) return "FAIL:" + key + "_plugin";
    if (key === "tableStatePush") {
      codec.beginEncoding();
      codec.encodeLong(-1n);
      codec.encodeObject(ts);
      if (!bytesEqual(raw, codec.getBuffer())) return "FAIL:table_roundtrip";
    }
  }

  return "OK";
}

if (typeof globalThis.__parityVectorsJson === "string") {
  globalThis.__parityResult = runParitySelfTest(globalThis.__parityVectorsJson);
}
