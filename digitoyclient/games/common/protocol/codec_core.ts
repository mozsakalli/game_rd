// Digitoy binary wire codec (M.Codec ile bayt-bayt uyumlu, QuickJS + Browser + Node.js).
// UTF-8, BigInt64, ZOBJ (raw deflate) ve bilinmeyen alan/tip atlama dahildir.

export const PacketType = {
  NULL: 0,
  TRUE: 1,
  FALSE: 2,
  SHORT: 3,
  INT: 4,
  FLOAT: 5,
  LONG: 6,
  EMPTYSTR: 7,
  UTF: 8,
  DATE: 9,
  LIST: 10,
  DICT: 11,
  EOF: 12,
  ZOBJ: 13,
  LAST: 14,
  MAX: 256,
  UNKNOWN: -1,
} as const;

const UNIX_EPOCH = 1262296800n; // 2010-01-01T00:00:00Z

export interface ModelCodec<T = unknown> {
  encode(val: T | null | undefined, c: BinaryCodec): void;
  decode(c: BinaryCodec): T | null;
}

export class CodecRegistry {
  private readonly _byType = new Map<string, ModelCodec>();
  private readonly _byWire = new Map<string, ModelCodec>();

  register(typeName: string, wireName: string, codec: ModelCodec): void {
    this._byType.set(typeName, codec);
    this._byWire.set(wireName, codec);
    if (wireName !== typeName) {
      this._byWire.set(typeName, codec);
    }
  }

  forType(typeName: string): ModelCodec | undefined {
    return this._byType.get(typeName);
  }

  forWireName(wireName: string): ModelCodec | undefined {
    return this._byWire.get(wireName);
  }
}

export interface ZState {
  buf: Uint8Array;
  dv: DataView;
  len: number;
  pos: number;
}

// Saf JS UTF-8 encoder/decoder (QuickJS-ng'de TextEncoder/TextDecoder olmadan %100 calisir)
export function utf8Encode(str: string): Uint8Array {
  const out: number[] = [];
  for (let i = 0; i < str.length; i++) {
    let cp = str.charCodeAt(i);
    if (cp >= 0xd800 && cp <= 0xdbff && i + 1 < str.length) {
      const lo = str.charCodeAt(i + 1);
      if (lo >= 0xdc00 && lo <= 0xdfff) {
        cp = 0x10000 + ((cp - 0xd800) << 10) + (lo - 0xdc00);
        i++;
      }
    }
    if (cp < 0x80) {
      out.push(cp);
    } else if (cp < 0x800) {
      out.push(0xc0 | (cp >> 6), 0x80 | (cp & 0x3f));
    } else if (cp < 0x10000) {
      out.push(0xe0 | (cp >> 12), 0x80 | ((cp >> 6) & 0x3f), 0x80 | (cp & 0x3f));
    } else {
      out.push(
        0xf0 | (cp >> 18),
        0x80 | ((cp >> 12) & 0x3f),
        0x80 | ((cp >> 6) & 0x3f),
        0x80 | (cp & 0x3f),
      );
    }
  }
  return new Uint8Array(out);
}

export function utf8Decode(buf: Uint8Array, offset: number, length: number): string {
  let res = "";
  let i = offset;
  const end = offset + length;
  while (i < end) {
    const b0 = buf[i++];
    if (b0 < 0x80) {
      res += String.fromCharCode(b0);
    } else if ((b0 & 0xe0) === 0xc0 && i < end) {
      const b1 = buf[i++];
      res += String.fromCharCode(((b0 & 0x1f) << 6) | (b1 & 0x3f));
    } else if ((b0 & 0xf0) === 0xe0 && i + 1 < end) {
      const b1 = buf[i++];
      const b2 = buf[i++];
      res += String.fromCharCode(((b0 & 0x0f) << 12) | ((b1 & 0x3f) << 6) | (b2 & 0x3f));
    } else if ((b0 & 0xf8) === 0xf0 && i + 2 < end) {
      const b1 = buf[i++];
      const b2 = buf[i++];
      const b3 = buf[i++];
      const cp = (((b0 & 0x07) << 18) | ((b1 & 0x3f) << 12) | ((b2 & 0x3f) << 6) | (b3 & 0x3f)) - 0x10000;
      res += String.fromCharCode(0xd800 + (cp >> 10), 0xdc00 + (cp & 0x3ff));
    } else {
      res += "\ufffd";
    }
  }
  return res;
}

declare global {
  // eslint-disable-next-line no-var
  var digitoy: {
    inflateRaw?: (data: Uint8Array, rawLen: number) => Uint8Array | null;
    getDeviceInfo?: () => { deviceKey: string; method: string; legacyDeviceKey: string };
    mountPak?: (urlOrPath: string, prefix: string) => Promise<boolean>;
    unmountPak?: (prefix: string) => void;
  } | undefined;
}

export class BinaryCodec {
  // Test / Node.js ortami icin disaridan inflateRaw enjekte edilebilir
  static inflateRaw: ((data: Uint8Array, rawLen: number) => Uint8Array | null) | null = null;

  private _encBuf: Uint8Array = new Uint8Array(256);
  private _encDv: DataView = new DataView(this._encBuf.buffer);
  private _buf: Uint8Array = this._encBuf;
  private _dv: DataView = this._encDv;
  private _pos = 0;
  private _len = 0;
  readonly registry: CodecRegistry;

  constructor(registry: CodecRegistry) {
    this.registry = registry;
  }

  get eof(): boolean {
    return this._pos >= this._len;
  }

  beginEncoding(): void {
    this._buf = this._encBuf;
    this._dv = this._encDv;
    this._pos = 0;
    this._len = this._encBuf.length;
  }

  getBuffer(): Uint8Array {
    return this._encBuf.slice(0, this._pos);
  }

  beginDecoding(data: Uint8Array, length?: number, offset = 0): void {
    const len = length ?? (data.byteLength - offset);
    this._buf = data.subarray(offset, offset + len);
    this._dv = new DataView(this._buf.buffer, this._buf.byteOffset, this._buf.byteLength);
    this._pos = 0;
    this._len = len;
  }

  private grow(need: number): void {
    const req = this._pos + need;
    if (this._encBuf.length >= req) return;
    let next = this._encBuf.length < 128 ? 256 : this._encBuf.length * 2;
    while (next < req) next *= 2;
    const nb = new Uint8Array(next);
    nb.set(this._encBuf.subarray(0, this._pos));
    this._encBuf = nb;
    this._encDv = new DataView(nb.buffer);
    this._buf = nb;
    this._dv = this._encDv;
    this._len = next;
  }

  writeTag(tag: number): void {
    this.grow(1);
    this._buf[this._pos++] = tag & 0xff;
  }

  writeShort(v: number): void {
    this.grow(2);
    this._dv.setInt16(this._pos, v, false);
    this._pos += 2;
  }

  writeInt(v: number): void {
    this.grow(4);
    this._dv.setInt32(this._pos, v, false);
    this._pos += 4;
  }

  writeFloat32(v: number): void {
    this.grow(4);
    this._dv.setFloat32(this._pos, v, false);
    this._pos += 4;
  }

  writeLong64(v: bigint): void {
    this.grow(8);
    this._dv.setBigInt64(this._pos, v, false);
    this._pos += 8;
  }

  writeRawBytes(bytes: Uint8Array): void {
    this.grow(bytes.byteLength);
    this._buf.set(bytes, this._pos);
    this._pos += bytes.byteLength;
  }

  encodeKey(key: string): void {
    this.encodeString(key);
  }

  encodeString(value: string | null | undefined): void {
    if (value == null) {
      this.writeTag(PacketType.NULL);
    } else if (value.length === 0) {
      this.writeTag(PacketType.EMPTYSTR);
    } else {
      const bytes = utf8Encode(value);
      this.writeTag(PacketType.UTF);
      this.encodeInt(bytes.byteLength);
      this.writeRawBytes(bytes);
    }
  }

  encodeInt(v: number): void {
    const n = v | 0;
    if (n >= 0 && n <= 255 - PacketType.LAST) {
      this.writeTag(n + PacketType.LAST);
    } else if (n >= -32768 && n <= 32767) {
      this.writeTag(PacketType.SHORT);
      this.writeShort(n);
    } else {
      this.writeTag(PacketType.INT);
      this.writeInt(n);
    }
  }

  encodeLong(v: bigint): void {
    if (v >= 0n && v <= BigInt(255 - PacketType.LAST)) {
      this.writeTag(Number(v) + PacketType.LAST);
    } else if (v >= -32768n && v <= 32767n) {
      this.writeTag(PacketType.SHORT);
      this.writeShort(Number(v));
    } else if (v >= -2147483648n && v <= 2147483647n) {
      this.writeTag(PacketType.INT);
      this.writeInt(Number(v));
    } else {
      this.writeTag(PacketType.LONG);
      this.writeLong64(v);
    }
  }

  encodeBool(v: boolean): void {
    this.writeTag(v ? PacketType.TRUE : PacketType.FALSE);
  }

  encodeFloat(v: number): void {
    if (Number.isInteger(v) && v >= -9007199254740991 && v <= 9007199254740991) {
      this.encodeLong(BigInt(v));
    } else {
      this.writeTag(PacketType.FLOAT);
      this.writeFloat32(v);
    }
  }

  encodeDate(unixSec: bigint): void {
    this.writeTag(PacketType.DATE);
    this.writeInt(Number(unixSec - UNIX_EPOCH));
  }

  encodeList<T>(list: T[] | null | undefined, encodeItem: (item: T) => void): void {
    if (list == null) {
      this.writeTag(PacketType.NULL);
      return;
    }
    this.writeTag(PacketType.LIST);
    for (let i = 0; i < list.length; i++) encodeItem(list[i]);
    this.writeTag(PacketType.EOF);
  }

  encodeStringDict<V>(dict: Record<string, V> | null | undefined, encodeVal: (v: V) => void): void {
    if (dict == null) {
      this.writeTag(PacketType.NULL);
      return;
    }
    this.writeTag(PacketType.DICT);
    this.encodeKey("Dict");
    const keys = Object.keys(dict);
    for (let i = 0; i < keys.length; i++) {
      const k = keys[i];
      this.encodeKey(k);
      encodeVal(dict[k]);
    }
    this.writeTag(PacketType.EOF);
  }

  encodeMapDict<K, V>(dict: Map<K, V> | null | undefined, encodeKey: (k: K) => void, encodeVal: (v: V) => void): void {
    if (dict == null) {
      this.writeTag(PacketType.NULL);
      return;
    }
    this.writeTag(PacketType.DICT);
    this.encodeKey("Dict");
    for (const [k, v] of dict) {
      encodeKey(k);
      encodeVal(v);
    }
    this.writeTag(PacketType.EOF);
  }

  encodeObject(obj: unknown): void {
    if (obj == null) {
      this.writeTag(PacketType.NULL);
      return;
    }
    if (typeof obj === "object" && "$type" in obj && typeof (obj as { $type?: unknown }).$type === "string") {
      const ser = this.registry.forType((obj as { $type: string }).$type);
      if (ser) {
        ser.encode(obj, this);
        return;
      }
    }
    throw new Error("BinaryCodec.encodeObject: missing $type or unregistered model");
  }

  // ---- Decode ----

  peekTag(): number {
    return this._pos >= this._len ? PacketType.EOF : this._buf[this._pos];
  }

  readTag(): number {
    return this._pos >= this._len ? PacketType.EOF : this._buf[this._pos++];
  }

  readShort(): number {
    const v = this._dv.getInt16(this._pos, false);
    this._pos += 2;
    return v;
  }

  readInt(): number {
    const v = this._dv.getInt32(this._pos, false);
    this._pos += 4;
    return v;
  }

  readFloat32(): number {
    const v = this._dv.getFloat32(this._pos, false);
    this._pos += 4;
    return v;
  }

  readLong64(): bigint {
    const v = this._dv.getBigInt64(this._pos, false);
    this._pos += 8;
    return v;
  }

  enterZ(): ZState | null {
    if (this.peekTag() !== PacketType.ZOBJ) return null;
    this._pos++;
    const rawLen = this.readInt();
    const zLen = this.readInt();
    if (rawLen <= 0 || zLen <= 0 || zLen > this._len - this._pos) {
      throw new Error("BinaryCodec: bad ZOBJ header");
    }
    const compressed = this._buf.subarray(this._pos, this._pos + zLen);
    const inflate = BinaryCodec.inflateRaw ?? globalThis.digitoy?.inflateRaw ?? null;
    if (!inflate) {
      throw new Error("BinaryCodec: ZOBJ received but no inflateRaw provider is available");
    }
    const raw = inflate(compressed, rawLen);
    if (!raw || raw.byteLength !== rawLen) {
      throw new Error("BinaryCodec: ZOBJ inflate failed");
    }
    const saved: ZState = { buf: this._buf, dv: this._dv, len: this._len, pos: this._pos + zLen };
    this._buf = raw;
    this._dv = new DataView(raw.buffer, raw.byteOffset, raw.byteLength);
    this._len = rawLen;
    this._pos = 0;
    return saved;
  }

  exitZ(saved: ZState): void {
    this._buf = saved.buf;
    this._dv = saved.dv;
    this._len = saved.len;
    this._pos = saved.pos;
  }

  tryDecodeLong(tag: number = PacketType.UNKNOWN): bigint {
    const pkt = tag === PacketType.UNKNOWN ? this.readTag() : tag;
    switch (pkt) {
      case PacketType.NULL:
      case PacketType.FALSE:
        return 0n;
      case PacketType.TRUE:
        return 1n;
      case PacketType.SHORT:
        return BigInt(this.readShort());
      case PacketType.INT:
        return BigInt(this.readInt());
      case PacketType.LONG:
        return this.readLong64();
      default:
        if (pkt >= PacketType.LAST && pkt < PacketType.MAX) {
          return BigInt(pkt - PacketType.LAST);
        }
        this.skip(pkt);
        return 0n;
    }
  }

  tryDecodeFloat(tag: number = PacketType.UNKNOWN): number {
    const pkt = tag === PacketType.UNKNOWN ? this.readTag() : tag;
    switch (pkt) {
      case PacketType.NULL:
      case PacketType.FALSE:
        return 0;
      case PacketType.TRUE:
        return 1;
      case PacketType.SHORT:
        return this.readShort();
      case PacketType.INT:
        return this.readInt();
      case PacketType.LONG:
        return Number(this.readLong64());
      case PacketType.FLOAT:
        return this.readFloat32();
      default:
        if (pkt >= PacketType.LAST && pkt < PacketType.MAX) {
          return pkt - PacketType.LAST;
        }
        this.skip(pkt);
        return 0;
    }
  }

  tryDecodeBool(tag: number = PacketType.UNKNOWN): boolean {
    const pkt = tag === PacketType.UNKNOWN ? this.readTag() : tag;
    if (pkt === PacketType.TRUE) return true;
    if (pkt === PacketType.FALSE) return false;
    this.skip(pkt);
    return false;
  }

  tryDecodeString(tag: number = PacketType.UNKNOWN): string | null {
    const pkt = tag === PacketType.UNKNOWN ? this.readTag() : tag;
    if (pkt === PacketType.NULL) return null;
    if (pkt === PacketType.EMPTYSTR) return "";
    if (pkt === PacketType.UTF) {
      const len = Number(this.tryDecodeLong());
      const s = utf8Decode(this._buf, this._pos, len);
      this._pos += len;
      return s;
    }
    this.skip(pkt);
    return null;
  }

  tryReadKey(): string | null {
    return this.tryDecodeString();
  }

  tryDecodeDate(tag: number = PacketType.UNKNOWN): bigint {
    const pkt = tag === PacketType.UNKNOWN ? this.readTag() : tag;
    if (pkt === PacketType.NULL) return 0n;
    if (pkt === PacketType.DATE) return UNIX_EPOCH + BigInt(this.readInt());
    this.skip(pkt);
    return 0n;
  }

  decodeList<T>(decodeItem: () => T): T[] | null {
    const pkt = this.readTag();
    if (pkt === PacketType.NULL) return null;
    if (pkt !== PacketType.LIST) {
      this.skip(pkt);
      return null;
    }
    const list: T[] = [];
    while (!this.eof && this.peekTag() !== PacketType.EOF) {
      list.push(decodeItem());
    }
    this.readTag(); // EOF
    return list;
  }

  decodeStringDict<V>(decodeVal: () => V): Record<string, V> | null {
    const pkt = this.readTag();
    if (pkt === PacketType.NULL) return null;
    if (pkt !== PacketType.DICT) {
      this.skip(pkt);
      return null;
    }
    if (this.tryReadKey() !== "Dict") {
      this.skipToEof();
      return null;
    }
    const dict: Record<string, V> = {};
    while (!this.eof && this.peekTag() !== PacketType.EOF) {
      const k = this.tryReadKey() ?? "";
      dict[k] = decodeVal();
    }
    this.readTag(); // EOF
    return dict;
  }

  decodeMapDict<K, V>(decodeKey: () => K, decodeVal: () => V): Map<K, V> | null {
    const pkt = this.readTag();
    if (pkt === PacketType.NULL) return null;
    if (pkt !== PacketType.DICT) {
      this.skip(pkt);
      return null;
    }
    if (this.tryReadKey() !== "Dict") {
      this.skipToEof();
      return null;
    }
    const map = new Map<K, V>();
    while (!this.eof && this.peekTag() !== PacketType.EOF) {
      const k = decodeKey();
      const v = decodeVal();
      map.set(k, v);
    }
    this.readTag(); // EOF
    return map;
  }

  decodeObject(): unknown {
    const z = this.enterZ();
    if (z) {
      const r = this.decodeObject();
      this.exitZ(z);
      return r;
    }
    const startPos = this._pos;
    const pkt = this.readTag();
    if (pkt === PacketType.NULL) return null;
    if (pkt !== PacketType.DICT) {
      this.skip(pkt);
      return null;
    }
    const typeKey = this.tryReadKey();
    if (!typeKey) {
      this.skipToEof();
      return null;
    }
    const ser = this.registry.forWireName(typeKey);
    if (!ser) {
      this.skipToEof();
      return null;
    }
    this._pos = startPos;
    return ser.decode(this);
  }

  readRawValue(): Uint8Array | null {
    if (this.peekTag() === PacketType.NULL) {
      this.readTag();
      return null;
    }
    const start = this._pos;
    this.skip();
    return this._buf.slice(start, this._pos);
  }

  skip(tag: number = PacketType.UNKNOWN): void {
    const pkt = tag === PacketType.UNKNOWN ? this.readTag() : tag;
    switch (pkt) {
      case PacketType.NULL:
      case PacketType.TRUE:
      case PacketType.FALSE:
      case PacketType.EMPTYSTR:
      case PacketType.EOF:
        return;
      case PacketType.SHORT:
        this._pos += 2;
        return;
      case PacketType.INT:
      case PacketType.FLOAT:
      case PacketType.DATE:
        this._pos += 4;
        return;
      case PacketType.LONG:
        this._pos += 8;
        return;
      case PacketType.UTF: {
        const len = Number(this.tryDecodeLong());
        this._pos += len;
        return;
      }
      case PacketType.ZOBJ: {
        this._pos += 4; // rawLen
        const zLen = this.readInt();
        this._pos += zLen;
        return;
      }
      case PacketType.LIST:
        while (!this.eof && this.peekTag() !== PacketType.EOF) this.skip();
        this.readTag();
        return;
      case PacketType.DICT:
        this.skipToEof();
        return;
      default:
        return; // inline 14..255 (0 extra bytes)
    }
  }

  skipToEof(): void {
    while (!this.eof && this.peekTag() !== PacketType.EOF) this.skip();
    this.readTag();
  }

  // ---- Sunucu cerceveleme yardimcilari (docs/server-protocol.md §3) ----

  encodeRequest(requestId: bigint, endpoint: number, body: unknown): Uint8Array {
    this.beginEncoding();
    this.encodeLong(requestId);
    this.encodeLong(BigInt(endpoint));
    this.encodeObject(body);
    return this.getBuffer();
  }

  decodePacket(data: Uint8Array): { requestId: bigint; payload: unknown } {
    this.beginDecoding(data);
    const requestId = this.tryDecodeLong();
    const payload = this.decodeObject();
    return { requestId, payload };
  }
}
