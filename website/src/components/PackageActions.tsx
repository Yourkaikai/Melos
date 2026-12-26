import { useEffect, useRef, useState } from 'react';
import { ArrowDown, ArrowUpRight, Check, Pause, Play } from 'lucide-react';
import { RELEASE, type Download } from '../data/release';
import { createTransfer, DigestMismatch, eligibleFile } from '../data/verifiedDownload';

type Phase = 'connecting' | 'receiving' | 'switching' | 'verifying' | 'paused' | 'failed' | 'damaged' | 'memory' | 'ready';
type Job = { filename: string; phase: Phase; received: number; speed?: number; seconds?: number; slow?: boolean; url?: string };
type Session = {
  finishing?: Promise<void>;
  transfer?: ReturnType<typeof createTransfer>;
  request?: AbortController;
  url?: string;
  expiry?: ReturnType<typeof setTimeout>;
};

function clear(session: Session) {
  session.request?.abort();
  clearTimeout(session.expiry);
  if (session.url) URL.revokeObjectURL(session.url);
  session.transfer = session.request = session.url = session.expiry = undefined;
}

// Both packages share one in-memory job. Browser downloads never start from an
// effect (locale switches, hydration and StrictMode must not trigger another save).
export function usePackageDownload() {
  const resource = useRef<Session>({});
  const [job, setJob] = useState<Job>();
  useEffect(() => {
    const session = resource.current;
    return () => clear(session);
  }, []);

  function cancel() {
    clear(resource.current);
    setJob(undefined);
  }

  async function start(file: Download, filename: string) {
    const session = resource.current;
    if (session.request) return;
    if (job?.filename !== filename || job.phase === 'ready') clear(session);
    const request = session.request = new AbortController();
    const current = () => session.request === request;
    const saved = session.transfer ? job?.received ?? 0 : 0;
    setJob({ filename, received: saved, phase: 'connecting' });
    const began = performance.now();
    let previous = began;
    let received = saved;
    let speed: number | undefined;
    let seconds: number | undefined;
    let lastEstimate = began;
    const history = [{ time: began, bytes: saved }];
    try {
      if (session.finishing) await session.finishing;
      if (!current()) return;
      request.signal.throwIfAborted();
      session.transfer ??= createTransfer(file, RELEASE.version, filename);
      const run = session.transfer(request.signal, state => {
        if (!current()) return;
        const now = performance.now();
        if (now - previous >= 750) {
          const sample = Math.max(0, state.received - received) / (now - previous) / 1000;
          speed = speed === undefined ? sample : 0.6 * speed + 0.4 * sample;
          previous = now;
          received = state.received;
          history.push({ time: now, bytes: received });
          while (history.length > 2 && now - history[1].time > 12000) history.shift();
          // An individual burst (or waiting for a new connection) is a poor
          // estimate. Suppress uncertain / very long ETAs, keep live speed.
          if (now - lastEstimate >= 3000) {
            lastEstimate = now;
            const window = now - history[0].time;
            const average = (received - history[0].bytes) / window / 1000;
            const eta = (file.size - received) / 1000000 / average;
            seconds = window >= 5000 && average > 0 && speed > average / 2 &&
              speed < average * 2 && eta <= 900 ? eta : undefined;
          }
        }
        const phase = state.verifying ? 'verifying' : state.recovering ? 'switching' :
          state.received > saved ? 'receiving' : 'connecting';
        setJob({ filename, received: state.received, phase, speed,
          seconds: phase === 'receiving' ? seconds : undefined,
          slow: phase === 'receiving' && now - began > 9000 &&
            (file.size - state.received) * (now - began) > 120000 * (state.received - saved) });
      });
      // Aborting fetch cannot cancel a digest already copying the entire
      // package. Serialize subsequent allocations until that promise settles.
      session.finishing = run.then(() => {}, () => {});
      const blob = await run;
      if (!current() || request.signal.aborted) return;
      session.transfer = undefined;
      const url = session.url = URL.createObjectURL(blob);
      setJob({ filename, received: file.size, phase: 'ready', url });
      // Give the user a real, second save link if automatic downloads were blocked.
      session.expiry = setTimeout(cancel, 120000);
      const a = document.createElement('a');
      a.href = url;
      a.download = filename;
      a.click();
    } catch (e) {
      if (!current()) return;
      if (e instanceof RangeError || (e instanceof DOMException && e.name === 'QuotaExceededError')) {
        clear(session);
        setJob({ filename, received: 0, phase: 'memory' });
      } else if (e instanceof DigestMismatch) {
        clear(session);
        setJob({ filename, received: 0, phase: 'damaged' });
      } else {
        const phase = request.signal.aborted ? 'paused' : 'failed';
        setJob(old => old && { ...old, phase, speed: undefined, seconds: undefined });
      }
    } finally {
      if (current()) session.request = undefined;
    }
  }

  return { job, start, cancel, pause: () => resource.current.request?.abort() };
}

interface PackageActionsProps {
  controller: ReturnType<typeof usePackageDownload>;
  zh: boolean;
  quick: boolean;
  mirror: string;
  file: {
    name: string; filename: string; download: Download; primary: boolean;
    label: string; githubLabel: string; mirrorLabel: string;
  };
}

export function PackageActions({ controller, zh, quick, mirror, file }: PackageActionsProps) {
  const { job, start, cancel, pause } = controller;
  const { download, filename } = file;
  const here = job?.filename === filename ? job : undefined;
  const busy = job && !here && job.phase !== 'ready' && job.phase !== 'damaged' && job.phase !== 'memory';
  const canVerify = quick && eligibleFile(download, RELEASE.version, filename);
  const button = file.primary ? 'btn-porcelain dl-btn' : 'btn-hairline dl-btn';
  const phase = here?.phase;
  const downloading = phase === 'receiving' || phase === 'switching' || phase === 'connecting';
  const paused = phase === 'paused' || phase === 'failed';
  const [directRequested, setDirectRequested] = useState(false);
  // CNB serves Content-Disposition: attachment. A normal link keeps the
  // page open without a second tab and also works when fetch is blocked.
  const domesticFirst = Boolean(zh && download.domestic);
  const transferClass = domesticFirst ? 'text-link dl-transfer-action' : button;
  function useDirectLink() {
    // Switching this file to a native download should not leave five range
    // requests running, or interrupt a different package in the other column.
    if (downloading) pause();
    setDirectRequested(true);
  }
  const domesticLink = download.domestic && (
    <a className={domesticFirst ? button : 'text-link dl-mirror'} href={download.domestic}
      rel="noreferrer" referrerPolicy="no-referrer"
      onClick={useDirectLink}>
      {domesticFirst && <ArrowDown size={14} aria-hidden="true" />}
      {domesticFirst ? '国内直连 · ' + file.name : zh ? '国内直连' : 'China mirror'}
    </a>
  );
  const status = zh ? {
    connecting: '正在连接下载线路…', receiving: '正在下载', switching: '正在切换线路…',
    verifying: '正在校验 SHA-256…', paused: '已暂停，留在本页可继续。',
    failed: '连接中断。可继续下载，或复制直链到迅雷。',
    memory: '可用内存不足，请使用直连下载。',
    damaged: '校验失败，已丢弃文件。请重试或改用 GitHub。',
    ready: '校验通过。请查看浏览器下载列表，未保存可再点一次。',
  } : {
    connecting: 'Connecting…', receiving: 'Downloading', switching: 'Switching routes…',
    verifying: 'Checking SHA-256…', paused: 'Paused. Stay on this page to resume.',
    failed: 'Interrupted. Resume here or use an alternative link.',
    memory: 'Not enough memory. Use a direct download link.',
    damaged: 'Checksum mismatch. File discarded. Retry or use GitHub.',
    ready: 'Verified. Check your browser downloads or save again.',
  };
  const pct = here ? Math.min(phase === 'ready' ? 100 : 99, Math.floor(here.received / download.size * 100)) : 0;
  const seconds = here?.seconds;
  const slow = phase === 'receiving' && here?.slow;
  const remaining = seconds === undefined || seconds < 5 ? '' :
    seconds >= 90 ? (zh ? '约 ' + Math.round(seconds / 60) + ' 分钟' : '~' + Math.round(seconds / 60) + ' min') :
    (zh ? '约 ' + Math.round(seconds / 5) * 5 + ' 秒' : '~' + Math.round(seconds / 5) * 5 + ' s');

  return (
    <>
      <div className="dl-col__actions">
        {domesticFirst && domesticLink}
        {canVerify ? (
          here?.url ? (
            <a className={transferClass} href={here.url} download={filename}>
              <Check size={15} aria-hidden="true" />{zh ? '再次保存' : 'Save again'}
            </a>
          ) : (
            <button type="button" className={transferClass} disabled={Boolean(busy) || phase === 'verifying'}
              onClick={downloading ? pause : () => {
                setDirectRequested(false);
                void start(download, filename);
              }}>
              {!domesticFirst && (downloading ? <Pause size={14} /> : paused ? <Play size={14} /> : <ArrowDown size={14} />)}
              <span>{downloading ? (zh ? '暂停' : 'Pause') : paused ? (zh ? '继续下载' : 'Resume') :
                phase === 'verifying' ? (zh ? '校验中' : 'Checking') :
                phase === 'damaged' ? (zh ? '重新下载' : 'Retry') :
                domesticFirst ? '多线下载' : (zh ? '快速下载' : 'Fast download · ') + file.name}</span>
            </button>
          )
        ) : !domesticFirst && (
          <a className={button} href={download.href} download>
            <ArrowDown size={14} aria-hidden="true" />{file.label}
          </a>
        )}
        {here && !here.url && phase !== 'damaged' && phase !== 'memory' && (
          <button type="button" className="text-link" onClick={() => {
            setDirectRequested(false);
            cancel();
          }}>{zh ? '取消' : 'Cancel'}</button>
        )}
        {!domesticFirst && domesticLink}
        {(canVerify || domesticFirst) && (
          <a className="text-link dl-mirror" href={download.href} target="_blank" rel="noopener noreferrer"
            referrerPolicy="no-referrer" download onClick={useDirectLink}>
            {download.domestic ? 'GitHub' : file.githubLabel}<ArrowDown size={13} aria-hidden="true" />
          </a>
        )}
        {mirror && (
          <a className="text-link dl-mirror" href={mirror} target="_blank" rel="noreferrer">
            {download.domestic && zh ? '夸克网盘' : file.mirrorLabel}<ArrowUpRight size={13} aria-hidden="true" />
          </a>
        )}
      </div>
      {canVerify && (
        <div className="dl-transfer">
          {here && phase !== 'damaged' && phase !== 'memory' && (
            <progress value={here.received} max={download.size} aria-label={file.name} />
          )}
          <div className="dl-transfer__line">
            <span role="status">{slow && download.domestic ?
              (zh ? '多线下载较慢，可试试国内直连。' : 'Slow transfer. You can try the China mirror.') :
              slow ?
              (zh ? '下载较慢，也可复制直链到迅雷。' : 'Slow connection. You can copy the direct link below.') :
              directRequested && paused ?
              (zh ? '请查看浏览器下载列表。本页已保留进度，可继续下载。' :
                'Check browser downloads. You can resume this transfer here.') :
              directRequested && !phase && !busy ?
              (zh ? '请查看浏览器下载列表。如果没有开始，试试「' + (domesticFirst ? '多线下载' : '快速下载') + '」。' :
                'Check your browser downloads. If nothing started, try Fast download.') :
              phase ? status[phase] : busy && (job.phase === 'paused' || job.phase === 'failed') ?
              (zh ? '另一个版本已暂停。取消原任务后可开始。' :
                'The other download is paused. Cancel it to start this one.') :
              busy ?
              (zh ? '另一个版本正在下载，可先取消该任务。' : 'Finish or cancel the other download first.') :
              domesticFirst ? '直连由 CNB 提供。多线下载支持暂停和自动校验。' :
              (zh ? '快速下载使用第三方加速线路，保存前自动校验。' : 'Uses third-party mirrors. SHA-256 verified before saving.')}</span>
            {here && phase !== 'ready' && phase !== 'damaged' && phase !== 'memory' && phase !== 'verifying' && (
              <span className="dl-transfer__stats">
                {remaining && remaining + ' · '}
                {phase === 'receiving' && here.speed !== undefined && here.speed > 0 &&
                  (here.speed < 0.1 ? Math.ceil(here.speed * 1000) + ' kB/s · ' : here.speed.toFixed(1) + ' MB/s · ')}
                {pct > 0 ? (slow && !remaining ? (here.received / 1000000).toFixed(1) + ' MB · ' : '') + pct + '%' :
                  here.received < 100000 ? Math.ceil(here.received / 1000) + ' kB' :
                  (here.received / 1000000).toFixed(1) + ' MB'}
              </span>
            )}
          </div>
        </div>
      )}
    </>
  );
}
