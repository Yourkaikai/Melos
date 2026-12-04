/**
 * Melos (Yourkaikai) creator sponsorship configuration.
 * Drop your own WeChat / Alipay QR images into `public/assets/` and set the paths below,
 * or add an Afdian link for the Support Melos modal.
 */
export const MELOS_SPONSOR = {
  creator: 'Yourkaikai',
  /** WeChat Pay QR image for Melos creator Yourkaikai */
  wechatQr: './assets/melos-wechat-pay.jpg',
  /** Alipay QR image for Melos creator Yourkaikai */
  alipayQr: './assets/melos-alipay-pay.jpg',
  /** Optional Afdian / Ko-fi URL (e.g. 'https://ifdian.net/a/your-id') */
  afdianUrl: '' as string,
} as const;
