import { useEffect, useRef, useState } from 'react';
import { ArrowUpRight, Heart, X } from 'lucide-react';
import { SITE_COPY, type Locale } from '../data/content';
import {
  GRADFLOW_REPO_URL,
  MELOS_COMMUNITY,
  MELOS_ISSUES_URL,
  MELOS_REPO_URL,
  RELEASE,
  UPSTREAM_AFDIAN_URL,
  UPSTREAM_AF_REPO_URL,
  UPSTREAM_FLUENT_REPO_URL,
} from '../data/release';
import { MELOS_SPONSOR } from '../data/sponsor';
import { SegmentedControl } from './SegmentedControl';

interface CommunityFooterProps {
  locale: Locale;
  sponsorTriggerRef: React.MutableRefObject<((tab?: 'melos' | 'upstream') => void) | null>;
}

export function CommunityFooter({ locale, sponsorTriggerRef }: CommunityFooterProps) {
  const zh = locale === 'zh';
  const copy = SITE_COPY[locale].community;
  const footer = SITE_COPY[locale].footer;
  const dialogRef = useRef<HTMLDialogElement>(null);

  const [sponsorTab, setSponsorTab] = useState<'melos' | 'upstream'>('melos');

  // Expose dialog opener cleanly to Header & DownloadSection
  useEffect(() => {
    sponsorTriggerRef.current = (tab = 'melos') => {
      setSponsorTab(tab);
      dialogRef.current?.showModal();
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

  const tabOptions = [
    { value: 'melos' as const, label: zh ? '支持 Melos · Yourkaikai' : 'Support Melos · Yourkaikai' },
    { value: 'upstream' as const, label: zh ? '致谢上游 · AF Media Bar' : 'Upstream · AF Media Bar' },
  ] as const;


  return (
    <>
      <footer className="site-footer" aria-labelledby="community-heading">
        <div className="desk-wrap">
          <div className="footer-layout">
            <div className="footer-brand">
              <h2 id="community-heading" className="footer-title">
                {zh ? '关于 Melos 与支持我们' : 'About Melos & Support'}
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
                <span>{zh ? 'Melos GitHub 开源仓库' : 'Melos on GitHub'}</span>
                <ArrowUpRight size={14} aria-hidden="true" />
              </a>
              <a href={MELOS_ISSUES_URL} target="_blank" rel="noreferrer">
                <span>{zh ? 'Issues / 问题反馈' : 'Issues & Feedback'}</span>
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
                onClick={() => {
                  setSponsorTab('melos');
                  dialogRef.current?.showModal();
                }}
              >
                <span>{zh ? '赞赏支持 Melos' : 'Support Melos'}</span>
                <Heart size={14} aria-hidden="true" />
              </button>
              {RELEASE.downloads && (
                <a href={RELEASE.downloads.source.href} download>
                  <span>{zh ? 'Melos 对应源码' : 'Melos Source Code'}</span>
                  <ArrowUpRight size={14} aria-hidden="true" />
                </a>
              )}
              <button
                type="button"
                onClick={() => {
                  setSponsorTab('upstream');
                  dialogRef.current?.showModal();
                }}
              >
                <span>{zh ? '上游开源致谢' : 'Upstream Open-Source Credits'}</span>
                <ArrowUpRight size={14} aria-hidden="true" />
              </button>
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
              {RELEASE.downloads ? <a href="./COPYING.txt">GPL-3.0-or-later</a> : <span>GPL-3.0-or-later</span>}
              <span>{footer.gradflow}</span>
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
              {sponsorTab === 'melos'
                ? copy.sponsorModal.title
                : zh
                  ? '上游开源项目致谢'
                  : 'Upstream Open-Source Credits'}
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

          <SegmentedControl
            className="sponsor-tabs"
            options={tabOptions}
            value={sponsorTab}
            onChange={setSponsorTab}
            ariaLabel={zh ? '切换赞赏 Melos 或上游致谢' : 'Switch between Melos sponsor and upstream credits'}
          />

          {sponsorTab === 'melos' ? (
            <>
              <p id="sponsor-dialog-note" className="sponsor-dialog__note">
                {zh
                  ? 'Melos 完全免费开源。使用微信或支付宝扫码，可以自选金额支持 Yourkaikai。'
                  : 'Melos is 100% free and open source. Scan with WeChat or Alipay to send Yourkaikai an amount you choose.'}
              </p>

              <div className="sponsor-dialog__codes">
                {MELOS_SPONSOR.wechatQr && (
                  <figure>
                    <img
                      src={MELOS_SPONSOR.wechatQr}
                      alt={zh ? 'Melos 微信赞赏码' : 'Melos WeChat Pay QR'}
                      width={754}
                      height={1024}
                      loading="lazy"
                    />
                    <figcaption>{copy.sponsorModal.wechat}</figcaption>
                  </figure>
                )}
                {MELOS_SPONSOR.alipayQr && (
                  <figure>
                    <img
                      src={MELOS_SPONSOR.alipayQr}
                      alt={zh ? 'Melos 支付宝赞赏码' : 'Melos Alipay QR'}
                      width={683}
                      height={1024}
                      loading="lazy"
                    />
                    <figcaption>{copy.sponsorModal.alipay}</figcaption>
                  </figure>
                )}
              </div>

              {MELOS_SPONSOR.afdianUrl && (
                <div className="sponsor-dialog__footer-links">
                  <a className="text-link sponsor-dialog__afdian" href={MELOS_SPONSOR.afdianUrl} target="_blank" rel="noreferrer">
                    <span>{copy.sponsorModal.afdian}</span>
                    <ArrowUpRight size={15} aria-hidden="true" />
                  </a>
                </div>
              )}
            </>
          ) : (
            <>
              <p id="sponsor-dialog-note" className="sponsor-dialog__note">
                {zh
                  ? '感谢 AF Media Bar 的原作者 AmorFate、上游贡献者，以及 FluentFlyout 和 GradFlow 的作者。'
                  : 'Thanks to AmorFate and the AF Media Bar contributors, and to the authors of FluentFlyout and GradFlow.'}
              </p>
              <div className="sponsor-dialog__footer-links">
                <a className="text-link sponsor-dialog__afdian" href={UPSTREAM_AFDIAN_URL} target="_blank" rel="noreferrer">
                  <span>{zh ? 'AmorFate 爱发电' : 'AmorFate on Afdian'}</span>
                  <ArrowUpRight size={15} aria-hidden="true" />
                </a>
                <a className="text-link sponsor-dialog__afdian" href={UPSTREAM_AF_REPO_URL} target="_blank" rel="noreferrer">
                  <span>AF Media Bar (MIT)</span>
                  <ArrowUpRight size={15} aria-hidden="true" />
                </a>
                <a className="text-link sponsor-dialog__afdian" href={`${UPSTREAM_AF_REPO_URL}/graphs/contributors`} target="_blank" rel="noreferrer">
                  <span>{zh ? 'AF Media Bar 贡献者' : 'AF Media Bar Contributors'}</span>
                  <ArrowUpRight size={15} aria-hidden="true" />
                </a>
                <a className="text-link sponsor-dialog__afdian" href={UPSTREAM_FLUENT_REPO_URL} target="_blank" rel="noreferrer">
                  <span>FluentFlyout (GPL-3.0-or-later)</span>
                  <ArrowUpRight size={15} aria-hidden="true" />
                </a>
                <a className="text-link sponsor-dialog__afdian" href={GRADFLOW_REPO_URL} target="_blank" rel="noreferrer">
                  <span>GradFlow (MIT)</span>
                  <ArrowUpRight size={15} aria-hidden="true" />
                </a>
              </div>
            </>
          )}
        </div>
      </dialog>
    </>
  );
}
