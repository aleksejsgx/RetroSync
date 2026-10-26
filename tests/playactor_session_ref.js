// Reference vectors for the Remote Play session (sign-in) crypto, produced by playactor's OWN code (ISC).
// Usage: node tests/playactor_session_ref.js <playactor dir> <server nonce hex> <RP-Key hex> <RegistKey hex>
const path = require("path"), crypto = require("crypto");
const pa = path.resolve(process.argv[2]);
require(path.join(pa, "node_modules/ts-node")).register({ transpileOnly: true, compilerOptions: { module: "commonjs" }, dir: pa });
const { ModernCryptoStrategy } = require(path.join(pa, "src/remoteplay/crypto/modern"));
const { RemotePlayPacketCodec } = require(path.join(pa, "src/remoteplay/codec"));
const { RemotePlayVersion } = require(path.join(pa, "src/remoteplay/model"));
const { DeviceType } = require(path.join(pa, "src/discovery/model"));
const { padBuffer, parseHexBytes } = require(path.join(pa, "src/remoteplay/protocol"));
const nonce = Buffer.from(process.argv[3], "hex"), rpKey = process.argv[4], regist = process.argv[5];
const rk = padBuffer(parseHexBytes(regist), 16);
const did = Buffer.concat([
  Buffer.from([0x00, 0x18, 0x00, 0x00, 0x00, 0x07, 0x00, 0x40, 0x00, 0x80]),
  crypto.createHash("sha256").update(rk).digest().slice(0, 16),
  Buffer.alloc(6),
]);
const creds = { registration: { "RP-Key": rpKey, "PS5-RegistKey": regist } };
const strat = () => new ModernCryptoStrategy(DeviceType.PS5, RemotePlayVersion.PS5_1);
const cli = new RemotePlayPacketCodec(strat(), creds, nonce);
const st = Buffer.alloc(4); st.writeInt32LE(1);
const out = {
  auth: cli.encodeBuffer(rk).toString("base64"),
  did: cli.encodeBuffer(did).toString("base64"),
  ostype: cli.encodeBuffer(Buffer.from("Win10.0.0", "utf-8")).toString("base64"),
  bitrate: cli.encodeBuffer(Buffer.alloc(4, 0)).toString("base64"),
  streamtype: cli.encodeBuffer(st).toString("base64"),
  seed: strat().generateAuthSeed(parseHexBytes(rpKey), nonce).toString("hex"),
  ambassador: strat().transformServerNonceForAuth(nonce).toString("hex"),
  didHex: did.toString("hex"),
};
console.log(JSON.stringify(out));
