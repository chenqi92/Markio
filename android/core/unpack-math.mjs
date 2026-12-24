// 数学字体换一种压法：WOFF2 里那一段是 Brotli 压的，安卓没有现成的能解，换成 zip 的压法，别的一个字节不动。
// design/fonts/markio-math.woff2 换过以后，在仓库里跑一遍：node android/core/unpack-math.mjs
import { createHash } from "node:crypto";
import { readFileSync, writeFileSync } from "node:fs";
import { brotliDecompressSync, deflateSync } from "node:zlib";

const file = readFileSync(new URL("../../design/fonts/markio-math.woff2", import.meta.url));
let at = 48;
const long = () => { while (file[at++] > 127); };
for (let left = file.readUInt16BE(12); left > 0; left--) {
  const flags = file[at++], index = flags & 63, turn = flags >> 6;
  if (index === 63) at += 4;
  long();
  // 字形那两张默认就是转过写法的，后面多一个长度
  if (index === 10 || index === 11 ? turn !== 3 : turn !== 0) long();
}
const tables = brotliDecompressSync(file.subarray(at, at + file.readUInt32BE(20)));
// 开头记着是从哪个文件来的，用例拿它看两边对不对得上
const out = Buffer.concat([createHash("sha256").update(file).digest(), file.subarray(0, at), deflateSync(tables, { level: 9 })]);
writeFileSync(new URL("src/main/resources/markio/markio-math.font", import.meta.url), out);
console.log(`${file.length} → ${out.length}`);
