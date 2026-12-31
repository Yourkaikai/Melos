// Manual release entry point. GitHub Actions remains the only publisher of
// binaries and update manifests. See installer/README.md for the recovery steps.
import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { existsSync, lstatSync, mkdirSync, mkdtempSync, readFileSync, readdirSync,
  realpathSync, rmSync, writeFileSync, copyFileSync, constants } from 'node:fs';
import { tmpdir } from 'node:os';
import { basename, dirname, join, resolve, sep } from 'node:path';
import { setTimeout as delay } from 'node:timers/promises';
import { releaseFiles, verifyMirror } from '../installer/cnb-release.mjs';
import { websiteRelease } from '../website/scripts/publish-sites.mjs';
import { verifyFile, applyVerifiedMirrors } from '../website/scripts/verify-downloads.mjs';

const root = resolve(import.meta.dirname, '..');
const repo = 'Yourkaikai/Melos';
const project = 'src/AFMediaBar/AFMediaBar.csproj';
const staged = 'installer/update-release.json';
const snapshot = 'website/src/data/release.json';
const readmes = ['README.md', 'README.en-US.md'];
const docs = [...readmes, snapshot];
const read = (file, cwd = root) => readFileSync(join(cwd, file), 'utf8');
const json = (file, cwd) => JSON.parse(read(file, cwd).replace(/^\uFEFF/, ''));
const formatted = value => JSON.stringify(value, null, 2) + '\n';
const versionPattern = /^(?:0|[1-9]\d*)\.(?:0|[1-9]\d*)\.(?:0|[1-9]\d*)$/;
const lines = s => s.replaceAll('\r\n', '\n');
function replaceOne(s, re, replacement) {
  assert.equal([...s.matchAll(re)].length, 1, 'Expected exactly one match for ' + re);
  return s.replace(re, () => replacement);
}

export function checkNotes(notes) {
  assert.equal(typeof notes.version, 'string');
  assert.match(notes.version, versionPattern);
  assert.ok(notes.version.split('.').every(n => Number(n) <= 65535), 'Invalid Windows version');
  for (const list of [notes.changelog, notes.englishChangelog]) {
    // Keep the full list within UpdateManifestParser.MaximumChangelogEntries.
    assert.ok(Array.isArray(list) && list.length && list.length <= 20 && list.every(s =>
      typeof s === 'string' && s.trim() && !/[\r\n\0]/.test(s)), 'Use 1 to 20 changes, one per line');
  }
  assert.equal(notes.changelog.length, notes.englishChangelog.length, 'Missing translation');
  assert.ok(notes.mandatory === undefined || notes.mandatory === false, 'Only optional updates are supported');
}

export function releaseMetadata(notes, current) {
  checkNotes(notes);
  const { version, changelog, englishChangelog } = notes;
  const tag = 'V' + version;
  const old = current[project].match(/<Version>([^<]+)<\/Version>/)?.[1];
  assert.ok(old && versionPattern.test(old));
  const delta = version.split('.').map((s, i) => Number(s) - Number(old.split('.')[i]));
  assert.ok(old === version || delta.find(x => x !== 0) > 0, 'Refusing to downgrade');
  assert.ok(current[project].includes('<ReleaseDisplayVersion>V' + old + '</ReleaseDisplayVersion>'));
  const result = {};
  const xml = replaceOne(current[project], /<Version>[^<]+<\/Version>/g, '<Version>' + version + '</Version>');
  result[project] = replaceOne(xml, /<ReleaseDisplayVersion>[^<]+<\/ReleaseDisplayVersion>/g,
    '<ReleaseDisplayVersion>' + tag + '</ReleaseDisplayVersion>');
  const bullets = list => list.map(s => '- ' + s).join('\n');
  result[staged] = formatted({ schemaVersion: 1, product: 'melos', version, mandatory: false,
    title: 'Melos ' + tag, changelog });
  const notesFile = lines(current['RELEASE_NOTES.md']);
  const footer = notesFile.slice(notesFile.lastIndexOf('\n\n') + 2).trim();
  assert.ok(footer.includes('SHA256SUMS.txt') && footer.includes('https://yourkaikai.github.io/Melos/'));
  result['RELEASE_NOTES.md'] = '# Melos ' + tag + '\n\n' + bullets(changelog) + '\n\n' + footer + '\n';
  for (const [name, changes] of [['CHANGELOG.md', changelog], ['CHANGELOG.en-US.md', englishChangelog]]) {
    const log = lines(current[name]);
    const first = log.search(/^## /m);
    assert.ok(first > 0 && log.slice(first).startsWith('## V' + old + '\n'), 'Check ' + name);
    const next = old === version ? log.indexOf('\n## ', first + 1) + 1 : first;
    assert.ok(next > 0 && !log.slice(next).split('\n').includes('## ' + tag), 'Duplicate release in ' + name);
    result[name] = log.slice(0, first) + '## ' + tag + '\n\n' + bullets(changes) + '\n\n' + log.slice(next);
  }
  return result;
}

function metadataFiles(cwd) {
  return Object.fromEntries([project, staged, 'RELEASE_NOTES.md', 'CHANGELOG.md', 'CHANGELOG.en-US.md']
    .map(name => [name, read(name, cwd)]));
}

function writeChanges(old, next) {
  for (const file of Object.keys(next)) assert.equal(read(file), old[file], file + ' changed while preparing release');
  for (const [file, text] of Object.entries(next)) {
    if (old[file] !== text) writeFileSync(join(root, file), text);
  }
}

function checkMetadata(tag, cwd) {
  const current = metadataFiles(cwd);
  const manifest = json(staged, cwd);
  assert.equal('V' + manifest.version, tag);
  const firstEnglish = lines(current['CHANGELOG.en-US.md']).split(/^## /m)[1];
  const englishChangelog = firstEnglish.split('\n').filter(s => s.startsWith('- ')).map(s => s.slice(2));
  const expected = releaseMetadata({ ...manifest, englishChangelog }, current);
  for (const name of Object.keys(expected))
    assert.ok(lines(current[name]) === lines(expected[name]), 'Inconsistent release metadata: ' + name);
}

function prepare(input) {
  const notes = JSON.parse(readFileSync(resolve(input), 'utf8').replace(/^\uFEFF/, ''));
  const old = metadataFiles(root);
  const next = releaseMetadata(notes, old);
  writeChanges(old, next);
  checkMetadata('V' + notes.version, root);
  console.log('Review and stage the release files:', ...Object.keys(next));
}

function command(bin, args, cwd = root, capture = false) {
  const out = execFileSync(bin, args, { cwd, encoding: 'utf8', windowsHide: true,
    stdio: capture ? ['ignore', 'pipe', 'inherit'] : 'inherit', maxBuffer: 8 * 1024 * 1024 });
  return capture ? out.trimEnd() : undefined;
}
const git = (...args) => command('git', args, root, true);
const gh = (...args) => JSON.parse(command('gh', args, root, true));
const api = path => gh('api', 'repos/' + repo + '/' + path);

function scratch() {
  const parent = realpathSync(tmpdir());
  const dir = mkdtempSync(join(parent, 'melos-release-'));
  return { dir, dispose() {
    assert.ok(dirname(dir) === parent && /^melos-release-[\w-]+$/.test(basename(dir)) &&
      !lstatSync(dir).isSymbolicLink() && realpathSync(dir) === dir);
    rmSync(dir, { recursive: true, maxRetries: 3 });
  } };
}

export function reviewFiles(files) {
  assert.ok(files.includes(staged) && files.includes(project), 'Stage the project, notes and reviewed changes first');
  for (const path of files) {
    assert.ok(![...docs, 'docs/latest.json', 'AGENTS.md', 'HANDOFF.md', 'docs/SETTINGS_UI_UPGRADE.md'].includes(path) &&
      !/^(?:docs\/handoff\/|artifacts\/)|(?:^|\/)\.env(?:\.|$)|\.(?:log|pfx|key|pem|trx)$/i.test(path),
    'Unrelated, private or post-release path staged: ' + path);
  }
}

function preflight(tag) {
  const tree = git('write-tree');
  const files = git('diff', '--cached', '--name-only', '-z', '--no-renames').split('\0').filter(Boolean);
  reviewFiles(files);
  git('diff', '--check');
  git('diff', '--cached', '--check');
  console.log('Checking', tag, 'from staged tree', tree, 'with', files.length, 'changed files');
  const temp = scratch();
  try {
    const cwd = temp.dir;
    git('checkout-index', '--all', '--prefix=' + cwd.replaceAll('\\', '/') + '/');
    assert.equal(git('write-tree'), tree, 'Index changed while exporting');
    checkMetadata(tag, cwd);
    const run = (bin, ...args) => command(bin, args, cwd);
    const ps = (...args) => run('pwsh', '-NoProfile', '-File', ...args);
    run('dotnet', 'restore', 'src/AFMediaBar.slnx', '-r', 'win-x64');
    // checkout-index omits .git. Reproduce the CI compiler's virtual source root in this export.
    run('dotnet', 'build', 'src/AFMediaBar.slnx', '-c', 'Release', '--no-restore',
      '-p:ContinuousIntegrationBuild=true', '-p:BuildInParallel=false', '-warnaserror',
      `-p:PathMap=${cwd}${sep}=/_/`);
    run('dotnet', 'test', 'tests/AFMediaBar.Layout.Tests/AFMediaBar.Layout.Tests.csproj',
      '-c', 'Release', '--no-build', '--no-restore');
    ps('tools/verify-architecture.ps1');
    for (const name of ['verify-focus-assets', 'relaunch-app', 'read-restart-evidence']) ps('tests/' + name + '.tests.ps1');
    const tests = readdirSync(join(cwd, 'tests')).filter(n => n.endsWith('.test.mjs'));
    assert.ok(tests.length);
    run(process.execPath, '--test', '--test-concurrency=1', ...tests.map(t => 'tests/' + t));
    run('dotnet', 'publish', project, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
      '--no-restore', '-p:ContinuousIntegrationBuild=true', '-p:BuildInParallel=false', '-o', 'artifacts/publish');
    ps('installer/build-installer.ps1', '-SkipPublish', '-Version', tag.slice(1), '-OutputDir', 'artifacts/preflight');
    assert.equal(git('write-tree'), tree, 'Index changed during preflight');
    console.log('Preflight passed:', tag, tree);
    return tree;
  } finally { temp.dispose(); }
}

async function waitForRun(workflow, sha, branch, event) {
  let previous = '';
  for (let count = 0; count < 180; ++count) {
    let runs;
    try {
      runs = gh('run', 'list', '--repo', repo, '--workflow', workflow, '--commit', sha,
        '--json', 'headBranch,headSha,event,url,status,conclusion');
    } catch (error) {
      if (count >= 179) throw error;
    }
    const run = runs?.find(r => r.headSha === sha && r.headBranch === branch && r.event === event);
    if (run && previous !== run.status) {
      previous = run.status;
      console.log(run.url, run.status, run.conclusion ?? '');
    }
    if (run?.status === 'completed') {
      assert.equal(run.conclusion, 'success', 'Inspect and rerun the failed jobs at ' + run.url);
      return;
    }
    await delay(15_000);
  }
  throw new Error('Timed out checking ' + workflow + ' for ' + sha);
}

function remoteHead(ref) {
  return git('ls-remote', '--refs', 'origin', 'refs/' + ref).split('\t')[0];
}

async function publish(tag) {
  const base = git('rev-parse', 'HEAD');
  assert.equal(remoteHead('heads/main'), base, 'Sync main first');
  assert.ok(!git('tag', '--list', tag) && !remoteHead('tags/' + tag), 'Tag already exists. Use finish.');
  const current = api('releases/latest').tag_name;
  assert.ok(/^V\d+(\.\d+){2}$/.test(current) &&
    current.localeCompare(tag, 'en', { numeric: true }) < 0, 'Release must be newer than ' + current);
  const tree = preflight(tag);
  assert.equal(git('rev-parse', 'HEAD'), base);
  assert.equal(remoteHead('heads/main'), base);
  assert.equal(git('write-tree'), tree);
  git('commit', '-m', 'Release Melos ' + tag);
  const commit = git('rev-parse', 'HEAD');
  assert.equal(git('rev-parse', 'HEAD^{tree}'), tree);
  assert.equal(git('rev-parse', 'HEAD^'), base);
  console.log('Publishing', tag, commit);
  git('push', 'origin', commit + ':refs/heads/main');
  assert.equal(remoteHead('heads/main'), commit);
  git('tag', tag, commit);
  git('push', 'origin', 'refs/tags/' + tag);
  console.log('Resume with: node tools/release-melos.mjs finish ' + tag + ' --push');
}

export function updateReadme(text, previous, tag, files) {
  assert.ok(previous.startsWith('V') && versionPattern.test(previous.slice(1)));
  const old = previous.replaceAll('.', '\\.');
  const current = text.match(/^## (?:下载|Download) Melos (V[\d.]+)\r?$/m)?.[1];
  assert.ok(current === previous || current === tag, 'Unexpected README download version');
  let result = text.replace(new RegExp(old + '(?![.][0-9]|[0-9])', 'g'), tag);
  for (const { name, size, original } of [files.installer, files.portable]) {
    assert.ok(result.includes(original), 'Missing download link for ' + name);
    let replaced = 0;
    result = result.split('\n').map(line => {
      if (!line.includes(name) || !line.includes(' MiB')) return line;
      ++replaced;
      return replaceOne(line, /\d+(?:\.\d+)? MiB/g, (size / 1048576).toFixed(1) + ' MiB');
    }).join('\n');
    assert.equal(replaced, 1, 'Missing or ambiguous file size: ' + name);
  }
  return replaceOne(result, /^# [a-f0-9]{64}(?=\r?$)/gm, '# ' + files.installer.sha256);
}

async function download(tag, files) {
  const dir = join(root, 'artifacts', tag);
  mkdirSync(dir, { recursive: true });
  const temp = scratch();
  try {
    for (const file of Object.values(files)) {
      const dest = join(dir, file.name);
      const present = existsSync(dest);
      const candidate = present ? dest : join(temp.dir, file.name);
      if (!present) {
        console.log('Downloading', file.name);
        command('gh', ['release', 'download', tag, '--repo', repo, '--pattern', file.name, '--output', candidate]);
      }
      const stat = lstatSync(candidate);
      assert.ok(stat.isFile() && stat.size === file.size, 'Unexpected file: ' + file.name);
      await verifyFile(candidate, file.sha256);
      if (!present) copyFileSync(candidate, dest, constants.COPYFILE_EXCL);
      console.log(file.name, file.size, file.sha256);
    }
  } finally { temp.dispose(); }
  const sums = read(files.checksums.name, dir).trim().split(/\r?\n/);
  for (const file of [files.installer, files.portable, files.source]) {
    const matches = sums.filter(s => s.endsWith(file.name));
    assert.ok(matches.length === 1 && matches[0].toLowerCase().startsWith(file.sha256 + ' '),
      'Invalid SHA256SUMS entry for ' + file.name);
  }
}

export function publishedData(tag, manifest, release, metadata, english) {
  assert.equal('V' + manifest.version, tag);
  for (const key of ['schemaVersion', 'product', 'version', 'mandatory', 'title', 'changelog'])
    assert.deepEqual(manifest[key], metadata[key], 'Manifest mismatch: ' + key);
  const files = releaseFiles(tag, repo, release);
  const data = websiteRelease(manifest, release, english, {});
  assert.equal(data.englishChangelog.length, data.changelog.length);
  const link = f => ({ href: f.original, size: f.size, sha256: f.sha256 });
  const downloads = { installer: link(files.installer), portable: link(files.portable), source: link(files.source),
    checksums: files.checksums.original };
  assert.ok(applyVerifiedMirrors(tag, downloads, manifest), 'CNB distribution is missing or unverified');
  assert.equal(downloads.installer.domestic, files.installer.url);
  assert.equal(downloads.portable.domestic, files.portable.url);
  return { data, files, downloads };
}

async function verify(tag) {
  checkMetadata(tag, root);
  const manifest = json('docs/latest.json');
  const release = api('releases/latest');
  const result = publishedData(tag, manifest, release, json(staged), read('CHANGELOG.en-US.md'));
  await download(tag, result.files);
  console.log('Checking the public CNB copies');
  await verifyMirror(result.files);
  for (const base of ['https://yourkaikai.github.io/Melos/', 'https://blue-mushroom-0c83d8000.5.azurestaticapps.net/']) {
    for (const name of ['latest.json', 'release.json']) {
      const res = await fetch(base + name + '?version=' + tag + '&ts=' + Date.now(),
        { signal: AbortSignal.timeout(30000), redirect: 'error' });
      assert.equal(res.status, 200);
      const live = await res.json();
      if (name === 'latest.json') assert.deepEqual(live, manifest);
      else {
        for (const key of Object.keys(result.data)) assert.deepEqual(live[key], result.data[key]);
        assert.deepEqual(live.downloads, result.downloads);
      }
      console.log('Verified', base + name, tag);
    }
  }
}

async function finish(tag) {
  const sha = remoteHead('tags/' + tag);
  assert.match(sha, /^[a-f0-9]{40}$/, 'Missing release tag');
  await waitForRun('release.yml', sha, tag, 'push');
  git('diff', '--cached', '--quiet');
  git('fetch', 'origin', 'main');
  git('merge', '--ff-only', 'origin/main');
  assert.equal(git('rev-parse', 'HEAD'), remoteHead('heads/main'));
  git('merge-base', '--is-ancestor', sha, 'HEAD');
  git('diff', '--quiet', sha, 'HEAD', '--', project, staged, 'CHANGELOG.en-US.md');
  git('diff', '--quiet', '--', staged, project, 'docs/latest.json', 'CHANGELOG.en-US.md');
  checkMetadata(tag, root);
  const { data, files } = publishedData(tag, json('docs/latest.json'), api('releases/latest'),
    json(staged), read('CHANGELOG.en-US.md'));
  await download(tag, files);
  const prev = JSON.parse(git('show', sha + ':' + snapshot)).version;
  const before = Object.fromEntries(docs.map(path => [path, read(path)]));
  const after = { [snapshot]: formatted(data) };
  for (const name of readmes) after[name] = updateReadme(before[name], prev, tag, files);
  for (const path of docs)
    assert.ok(before[path] === after[path] || git('diff', '--name-only', 'HEAD', '--', path) === '',
      'Local edits in ' + path);
  writeChanges(before, after);
  const site = join(root, 'website');
  command('pwsh', ['-NoProfile', '-Command', 'pnpm install --frozen-lockfile; exit $LASTEXITCODE'], site);
  command(process.execPath, ['--test', '--test-concurrency=1', ...readdirSync(join(site, 'scripts'))
    .filter(s => s.endsWith('.test.mjs')).map(s => 'scripts/' + s)], site);
  command('pwsh', ['-NoProfile', '-Command', 'pnpm build; exit $LASTEXITCODE'], site);
  git('diff', '--check');
  git('diff', '--cached', '--quiet');
  for (const file of docs) assert.ok(read(file) === after[file], file + ' was edited during verification');
  if (git('diff', '--name-only', 'HEAD', '--', ...docs)) {
    git('commit', '-m', 'Link verified Melos ' + tag + ' downloads and update website release notes', '--', ...docs);
    git('push', 'origin', 'HEAD:refs/heads/main');
  }
  const head = git('rev-parse', 'HEAD');
  assert.equal(head, remoteHead('heads/main'));
  const siteSha = git('log', '-1', '--format=%H', '--', snapshot);
  if (siteSha && siteSha !== sha) await waitForRun('publish-sites.yml', siteSha, 'main', 'push');
  await verify(tag);
}

async function main([action, arg, push, ...extra]) {
  if (action === 'prepare' && arg && !push) return prepare(arg);
  assert.ok(arg?.startsWith('V') && versionPattern.test(arg.slice(1)) && !extra.length, 'Expected Vx.y.z');
  if (action === 'check' && !push) return preflight(arg);
  if (action === 'verify' && !push) return verify(arg);
  assert.ok(['publish', 'finish'].includes(action) && push === '--push',
    'Publishing requires an explicit publish Vx.y.z --push or finish Vx.y.z --push');
  assert.equal(git('branch', '--show-current'), 'main');
  for (const args of [['--all', 'origin'], ['--push', '--all', 'origin']])
    assert.ok(/^(?:https:\/\/github\.com\/|git@github\.com:)Yourkaikai\/Melos(?:\.git)?$/.test(
      git('remote', 'get-url', ...args)), 'Expected a single official origin URL');
  if (action === 'publish') await publish(arg);
  await finish(arg);
}

if (import.meta.main) main(process.argv.slice(2)).catch(error => {
  console.error(error.message);
  process.exitCode = 1;
});
