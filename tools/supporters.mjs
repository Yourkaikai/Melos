import { readFile, rename, rm, writeFile } from 'node:fs/promises';
import { fileURLToPath } from 'node:url';
import { resolve } from 'node:path';
import { createInterface } from 'node:readline/promises';
import { stdin, stdout } from 'node:process';

const file = fileURLToPath(new URL('../docs/supporters.json', import.meta.url));

function normalize(raw) {
  if (typeof raw !== 'string' || raw.length > 64 || /\p{Cc}/u.test(raw)) throw Error('代号格式错误');
  const name = raw.trim().normalize('NFKC');
  if (!/^[\p{L}\p{Nd}][\p{L}\p{Nd} _·-]{0,15}$/u.test(name) || /[\uD800-\uDFFF]/.test(name) ||
      !/\p{L}/u.test(name) || /\p{Nd}{5}/u.test(name)) {
    throw Error('请用 1 到 16 个字，文字或数字开头，至少一个文字，连续数字不超过四位。不要填写真实姓名、联系方式或订单号。');
  }
  return name;
}

export function validate(names) {
  if (!Array.isArray(names)) throw Error('名单应为代号数组');
  if (names.length > 2000 || Buffer.byteLength(JSON.stringify(names, null, 2) + '\n') > 256 * 1024)
    throw Error('感谢名单超过应用可读取的大小');
  if (names.some((name, i) => i && name < names[i - 1])) throw Error('名单请按代号排序');
  const seen = new Set();
  for (const name of names) {
    const key = normalize(name).toUpperCase();
    if (normalize(name) !== name || seen.has(key)) throw Error('代号重复或格式错误，请与本人确认');
    seen.add(key);
  }
  return names;
}

export function change(names, { action, alias, previous, verified, consent }) {
  validate(names);
  if (!['add', 'rename', 'remove'].includes(action)) throw Error('未知操作');
  if (verified !== true) throw Error('请先核实到账或原私信');
  if (action !== 'remove' && consent !== true) throw Error('需要本人明确同意公开该代号');
  const next = [...names];
  if (action === 'add') next.push(normalize(alias));
  else {
    const index = next.indexOf(normalize(previous));
    if (index < 0) throw Error('找不到原代号');
    if (action === 'remove') next.splice(index, 1);
    else next[index] = normalize(alias);
  }
  return validate(next.sort());
}

async function main() {
  const original = await readFile(file, 'utf8');
  if (Buffer.byteLength(original) > 256 * 1024) throw Error('感谢名单文件过大');
  const names = validate(JSON.parse(original.replace(/^\uFEFF/, '')));
  console.log('Melos 公开代号数量', names.length);
  if (process.argv[2] === '--check') return;
  if (!stdin.isTTY || process.argv.length !== 2) throw Error('请在终端运行 node tools/supporters.mjs 或使用 --check');
  const ui = createInterface({ input: stdin, output: stdout });
  const confirm = async prompt => (await ui.question(prompt + ' 输入“确认”继续，直接回车取消 ')).trim() === '确认';
  try {
    const action = ({ 1: 'add', 2: 'rename', 3: 'remove' })[await ui.question('1 新增或补登  2 改名  3 撤下  回车退出 ')];
    if (!['add', 'rename', 'remove'].includes(action)) return;
    const previous = action === 'add' ? undefined : normalize(await ui.question('原代号 '));
    const alias = action === 'remove' ? undefined : normalize(await ui.question('仅输入本人想公开的代号 '));
    const verified = await confirm(action === 'add' ? '已在收款方账单核实这笔支持，且未用它重复登记？' : '已在原私信中核实本人要求修改或撤下？');
    if (!verified) return;
    const consent = action !== 'remove' && await confirm('本人同意在软件、官网和公开仓库展示「' + alias + '」？');
    if (action !== 'remove' && !consent) return;
    const next = change(names, { action, previous, alias, verified, consent });
    const temp = file + '.' + process.pid + '.tmp';
    await writeFile(temp, JSON.stringify(next, null, 2) + '\n', { flag: 'wx' });
    try {
      if (await readFile(file, 'utf8') !== original) throw Error('名单已被其他人修改，请重新核对');
      await rename(temp, file);
    } finally { await rm(temp, { force: true }); }
    console.log('已更新本地名单，待下一次构建。');
  } finally { ui.close(); }
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  main().catch(error => { console.error(error.message); process.exitCode = 1; });
}
