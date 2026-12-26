import { useEffect, useRef } from 'react';
import { ArrowUpRight, Heart, X } from 'lucide-react';
import { SITE_COPY, type Locale } from '../data/content';
import {
  MELOS_COMMUNITY,
  MELOS_ISSUES_URL,
  MELOS_REPO_URL,
  RELEASE,
} from '../data/release';
import supporters from '../../../docs/supporters.json';
import { MELOS_SPONSOR } from '../data/sponsor';

interface CommunityFooterProps {
  locale: Locale;
  sponsorTriggerRef: React.MutableRefObject<(() => void) | null>;
}

export function CommunityFooter({ locale, sponsorTriggerRef }: CommunityFooterProps) {
  const zh = locale === 'zh';
  const copy = SITE_COPY[locale].community;
  const footer = SITE_COPY[locale].footer;
  const dialogRef = useRef<HTMLDialogElement>(null);

  // Expose dialog opener cleanly to Header & DownloadSection
  useEffect(() => {
    sponsorTriggerRef.current = () => {
      if (!dialogRef.current?.open) dialogRef.current?.showModal();
    };
    return () => {
      sponsorTriggerRef.current = null;
    };
  }, [sponsorTriggerRef]);

  // Light-dismiss fallback for browsers without native closedby="any"
  useEffect(() => {
    const dialog = dialogRef.current;
    if (!dialog || 'closedBy' in HTMLDialogElement.prototype) return;
    const isOutside = (e: PointerEvent) => {
      const r = dialog.getBoundingClientRect();
      return e.clientX < r.left || e.clientX > r.right || e.clientY < r.top || e.clientY > r.bottom;
    };
    let pressedOutside = false;
    const onDown = (e: PointerEvent) => {
      pressedOutside = isOutside(e);
    };
    const onUp = (e: PointerEvent) => {
      if (pressedOutside && isOutside(e)) dialog.close();
    };
    dialog.addEventListener('pointerdown', onDown);
    dialog.addEventListener('pointerup', onUp);
    return () => {
      dialog.removeEventListener('pointerdown', onDown);
      dialog.removeEventListener('pointerup', onUp);
    };
  }, []);

  return (
    <>
      <footer className="site-footer" aria-labelledby="community-heading">
        <div className="desk-wrap">
          <div className="footer-layout">
            <div className="footer-brand">
              <h2 id="community-heading" className="footer-title">
                {zh ? '关于 Melos' : 'About Melos'}
              </h2>
              <p className="footer-lede">
                {zh
                  ? 'Melos 由 Yourkaikai 维护，基于 GNU GPL-3.0-or-later 开源。感谢每一位把 Melos 留在任务栏听歌的朋友。'
                  : 'Melos is maintained by Yourkaikai under GNU GPL-3.0-or-later. Thank you for keeping Melos spinning in your taskbar.'}
              </p>
            </div>

            <nav
              className="footer-links"
              aria-label={zh ? 'Melos 社区、反馈与赞助' : 'Melos community, feedback, and sponsorship'}
            >
              <a href={MELOS_REPO_URL} target="_blank" rel="noreferrer">
                <span>{zh ? 'GitHub 仓库' : 'Melos on GitHub'}</span>
                <ArrowUpRight size={14} aria-hidden="true" />
              </a>
              <a href={MELOS_ISSUES_URL} target="_blank" rel="noreferrer">
                <span>{zh ? '反馈问题' : 'Issues & Feedback'}</span>
                <ArrowUpRight size={14} aria-hidden="true" />
              </a>
              {MELOS_COMMUNITY.qqGroupJoinUrl && (
                <a href={MELOS_COMMUNITY.qqGroupJoinUrl} target="_blank" rel="noreferrer">
                  <span>
                    {zh
                      ? `加入 Melos 交流群${MELOS_COMMUNITY.qqGroupNumber ? `（${MELOS_COMMUNITY.qqGroupNumber}）` : ''}`
                      : 'Join Community'}
                  </span>
                  <ArrowUpRight size={14} aria-hidden="true" />
                </a>
              )}
              <button
                type="button"
                className="footer-support"
                aria-haspopup="dialog"
                aria-controls="sponsor-dialog"
                onClick={() => { if (!dialogRef.current?.open) dialogRef.current?.showModal(); }}
              >
                <span>{zh ? '支持 Melos' : 'Support Melos'}</span>
                <Heart size={14} aria-hidden="true" />
              </button>
              {RELEASE.downloads && (
                <a href={RELEASE.downloads.source.href} download>
                  <span>{zh ? '下载源码' : 'Melos Source Code'}</span>
                  <ArrowUpRight size={14} aria-hidden="true" />
                </a>
              )}
            </nav>
          </div>

          <div className="footer-colophon">
            <a
              className="brand-mark"
              href="#top"
              aria-label={zh ? '回到 Melos 官网顶部' : 'Back to the top of Melos'}
            >
              <span className="brand-symbol" aria-hidden="true" />
              <span>Melos</span>
            </a>
            <div className="footer-credits">
              <span>Melos © 2026 Yourkaikai</span>
              <a href={zh ? './privacy/' : './privacy/en/'}>{zh ? '隐私政策' : 'Privacy policy'}</a>
              {RELEASE.downloads ? <a href="./COPYING.txt">GPL-3.0-or-later</a> : <span>GPL-3.0-or-later</span>}
              <a href={MELOS_REPO_URL + (zh ? '/blob/main/README.md#许可与致谢' : '/blob/main/README.en-US.md#license-and-credits')} target="_blank" rel="noreferrer">{footer.notices}</a>
            </div>
          </div>
        </div>
      </footer>

      <dialog
        ref={dialogRef}
        id="sponsor-dialog"
        aria-labelledby="sponsor-dialog-title"
        aria-describedby="sponsor-dialog-note"
        className="optical-dialog sponsor-dialog"
        {...({ closedby: 'any' } as Record<string, string>)}
      >
        <div className="optical-dialog__surface">
          <div className="optical-dialog__head">
            <h1 id="sponsor-dialog-title" className="dialog-heading">
              {copy.sponsorModal.title}
            </h1>
            <form method="dialog">
              <button
                type="submit"
                className="optical-dialog__close"
                aria-label={copy.sponsorModal.close}
              >
                <X size={18} aria-hidden="true" />
              </button>
            </form>
          </div>

          <p id="sponsor-dialog-note" className="sponsor-dialog__note">
            {zh
              ? 'Melos 完全免费开源。使用微信或支付宝扫码，可以自选金额支持 Yourkaikai。'
              : 'Melos is 100% free and open source. Scan with WeChat or Alipay to send Yourkaikai an amount you choose.'}
          </p>

          <div className="sponsor-dialog__codes">
            {MELOS_SPONSOR.wechatQr && (
              <figure>
                <a href={MELOS_SPONSOR.wechatQr} target="_blank" rel="noreferrer"
                   title={zh ? '打开原图扫码' : 'Open full-size code'}>
                  <img
                    src={MELOS_SPONSOR.wechatQr}
                    alt={zh ? 'Melos 微信赞赏码' : 'Melos WeChat Pay QR'}
                    width={754}
                    height={1024}
                    loading="lazy"
                  />
                </a>
                <figcaption>{copy.sponsorModal.wechat}</figcaption>
              </figure>
            )}
            {MELOS_SPONSOR.alipayQr && (
              <figure>
                <a href={MELOS_SPONSOR.alipayQr} target="_blank" rel="noreferrer"
                   title={zh ? '打开原图扫码' : 'Open full-size code'}>
                  <img
                    src={MELOS_SPONSOR.alipayQr}
                    alt={zh ? 'Melos 支付宝赞赏码' : 'Melos Alipay QR'}
                    width={683}
                    height={1024}
                    loading="lazy"
                  />
                </a>
                <figcaption>{copy.sponsorModal.alipay}</figcaption>
              </figure>
            )}
          </div>

          <section className="sponsor-thanks">
            <h2>{zh ? '谢谢你，让 Melos 继续播放' : 'Thank you for keeping Melos playing'}</h2>
            <p>{zh
              ? '谢谢每一位请过我喝奶茶的朋友，也特别谢谢没有留下名字的你。'
              : 'Thank you for the milk tea, especially if you never left a name.'}</p>
            {supporters.length > 0 && (
              <ul>{supporters.map(name => <li key={name}>{name}</li>)}</ul>
            )}
            <details>
              <summary>{zh ? '想留名或补登记？无需再付款' : 'Add your name, including for past support'}</summary>
              <p>{zh
                ? '想匿名的话，什么都不用做。想留名，请在 B 站或小红书私信作者，附上支付平台和大致时间。无需发完整账单。核对到账后，代号会随名单更新展示。'
                : 'Anonymity is the default. To join, privately message the author on Bilibili or Xiaohongshu with the payment platform and approximate date. No repeat payment or full receipt needed. Your alias appears after verification and the next update.'}</p>
              <p>{zh
                ? '私信示例 › 我支持过 Melos，同意在软件、官网和公开仓库的感谢名单里署名「你的代号」。'
                : 'Sample message › I supported Melos and agree to be credited as “your alias” in the app, website and public repository.'}</p>
              <p>{zh
                ? '代号最多 16 个字，请勿填真名或联系方式。改名或撤下请在原私信里联系，旧版本和公开仓库历史可能保留原代号。'
                : 'Choose up to 16 characters, without real names or contact details. Request changes or removal in the same thread. Earlier releases and public repository history may retain your old alias.'}</p>
            </details>
          </section>

          {MELOS_SPONSOR.afdianUrl && (
            <div className="sponsor-dialog__footer-links">
              <a className="text-link sponsor-dialog__afdian" href={MELOS_SPONSOR.afdianUrl} target="_blank" rel="noreferrer">
                <span>{copy.sponsorModal.afdian}</span>
                <ArrowUpRight size={15} aria-hidden="true" />
              </a>
            </div>
          )}
        </div>
      </dialog>
    </>
  );
}
