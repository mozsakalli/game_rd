import fs from "node:fs";
import path from "node:path";
import zlib from "node:zlib";
import { fileURLToPath } from "node:url";
import { BinaryCodec } from "../dist/protocol/codec_core.js";
import { runParitySelfTest } from "../dist/protocol/parity_selftest.js";

const here = path.dirname(fileURLToPath(import.meta.url));
const vecPath = path.join(here, "parity_vectors.g.json");

BinaryCodec.inflateRaw = (data, rawLen) => {
  const out = zlib.inflateRawSync(data);
  return out.byteLength === rawLen ? new Uint8Array(out.buffer, out.byteOffset, out.byteLength) : null;
};

const json = fs.readFileSync(vecPath, "utf8");
const res = runParitySelfTest(json);
if (res !== "OK") {
  console.error("[common/protocol parity] FAIL:", res);
  process.exit(1);
}
console.log("[common/protocol parity] PASS (C# M.Codec <-> TS BinaryCodec + ZOBJ)");
