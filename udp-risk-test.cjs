const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const filename = path.join(__dirname, 'udp-risk.js');
const context = vm.createContext({});
vm.runInContext(fs.readFileSync(filename, 'utf8'), context, { filename });
assert.equal(typeof context.udpRisk, 'function');

const ipv4 = '8.8.8.8';
const otherIPv4 = '1.1.1.1';
const ipv6 = '2001:4860:4860::8888';
const otherIPv6 = '2606:4700:4700::1111';

const cases = [
  ['无 UDP 数据', [], ipv4, true, 'unknown', '无法判断', /缺少/],
  ['无 HTTPS 数据', [ipv4], '', true, 'unknown', '无法判断', /缺少/],
  ['两项数据均为空', [], '', true, 'unknown', '无法判断', /缺少/],
  ['未连接且出口不同', [otherIPv4], ipv4, false, 'unknown', '无法判断', /未连接/],
  ['IPv4 全部匹配', [ipv4, ipv4], ipv4, true, 'ok', '本次一致', /仅说明本次/],
  ['IPv6 匹配', [ipv6], ipv6, true, 'ok', '本次一致', /仅说明本次/],
  ['IPv4 出口不同', [otherIPv4], ipv4, true, 'warn', '可能泄露', /不能单独证实/],
  ['IPv6 出口不同', [otherIPv6], ipv6, true, 'warn', '可能泄露', /不能单独证实/],
  ['仅有 IPv6 UDP', [ipv6, otherIPv6], ipv4, true, 'unknown', '无法判断', /地址族不同/],
  ['仅有 IPv4 UDP', [ipv4, otherIPv4], ipv6, true, 'unknown', '无法判断', /地址族不同/],
  ['混合族中 IPv4 匹配', [otherIPv6, ipv4], ipv4, true, 'ok', '本次一致', /同地址族.*仅说明本次/],
  ['混合族中 IPv6 匹配', [otherIPv4, ipv6], ipv6, true, 'ok', '本次一致', /同地址族.*仅说明本次/],
  ['混合族中 IPv4 部分匹配', [ipv4, ipv6, otherIPv4], ipv4, true, 'warn', '可能泄露', /同地址族.*不能单独证实/],
  ['混合族中 IPv6 部分匹配', [otherIPv6, ipv4, ipv6], ipv6, true, 'warn', '可能泄露', /同地址族.*不能单独证实/],
];

for (const [name, addresses, reference, connected, tone, label, reason] of cases) {
  const result = context.udpRisk(addresses, reference, connected);
  assert.deepEqual(Object.keys(result).sort(), ['label', 'reason', 'tone'], name);
  assert.equal(result.label, label, name);
  assert.equal(result.tone, tone, name);
  assert.match(result.reason, reason, name);
}

const thirdIPv4 = '9.9.9.9';
const directCases = [
  ['IPv4 混合出口中命中直连', [ipv4, thirdIPv4, otherIPv4], ipv4, true, otherIPv4, 'warn', '检测到直连 IP 暴露', /命中直连/],
  ['IPv6 命中直连', [ipv4, otherIPv6], ipv6, true, otherIPv6, 'warn', '检测到直连 IP 暴露', /命中直连/],
  ['直连与代理相同', [ipv4], ipv4, true, ipv4, 'unknown', '无法区分', /IP 相同/],
  ['UDP 出口与两者都不同', [thirdIPv4], ipv4, true, otherIPv4, 'warn', '出口异常', /既不同于代理，也不同于直连/],
  ['部分 UDP 匹配代理，其余异常', [ipv4, thirdIPv4], ipv4, true, otherIPv4, 'warn', '出口异常', /既不同于代理，也不同于直连/],
  ['同族 UDP 只匹配代理', [ipv4, otherIPv6], ipv4, true, otherIPv4, 'ok', '未见直连暴露', /均与代理 IP 一致/],
  ['直连为空回退原结论', [otherIPv4], ipv4, true, '', 'warn', '可能泄露', /不能单独证实/],
  ['直连不同族回退原结论', [ipv4, ipv6], ipv4, true, ipv6, 'ok', '本次一致', /仅说明本次/],
  ['无同族 UDP 时不比较', [ipv6], ipv4, true, otherIPv4, 'unknown', '无法判断', /地址族不同/],
  ['无 UDP 数据时不比较', [], ipv4, true, otherIPv4, 'unknown', '无法判断', /缺少/],
  ['无代理参照时不比较', [otherIPv4], '', true, otherIPv4, 'unknown', '无法判断', /缺少/],
  ['未连接时不比较', [otherIPv4], ipv4, false, otherIPv4, 'unknown', '无法判断', /未连接/],
  ['非布尔真值回退原结论', [otherIPv4], ipv4, 1, otherIPv4, 'warn', '可能泄露', /不能单独证实/],
];

for (const [name, addresses, reference, connected, direct, tone, label, reason] of directCases) {
  const result = context.udpRisk(addresses, reference, connected, direct);
  assert.deepEqual(Object.keys(result).sort(), ['label', 'reason', 'tone'], name);
  assert.equal(result.label, label, name);
  assert.equal(result.tone, tone, name);
  assert.match(result.reason, reason, name);
}
