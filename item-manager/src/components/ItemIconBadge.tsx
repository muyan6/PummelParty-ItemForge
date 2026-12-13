import { useEffect, useState } from 'react';

interface ItemIconBadgeProps {
  id: number;
  iconKey: string;
  color: string;
  hasCustomIcon: boolean;
  iconVersion?: number;
  size?: 'sm' | 'md' | 'lg';
}

/**
 * 手绘桌游贴纸风格双色/多色矢量图标（粗墨描边，零 AI 霓虹发光）
 */
function StickerSvg({ iconKey, color }: { iconKey: string; color: string }) {
  const ink = '#181512';
  switch (iconKey) {
    case 'chicken':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          {/* 鸡冠 */}
          <path d="M18 14c0-4 3-6 5-3 2-4 6-3 6 2 3-1 5 2 3 5H17z" fill="#FF4D3D" stroke={ink} strokeWidth="2.4" strokeLinejoin="round" />
          {/* 胖鸡身 */}
          <path d="M13 28c0-9 6-14 13-14 7 0 11 5 11 12 0 8-5 13-13 13-7 0-11-4-11-11z" fill="#FFFDF7" stroke={ink} strokeWidth="2.5" />
          {/* 翅膀 */}
          <path d="M14 27c-3 1-5 5-2 8 3 2 7 0 8-4" fill="#FFE6A7" stroke={ink} strokeWidth="2.3" strokeLinecap="round" />
          {/* 尖嘴与眼睛 */}
          <polygon points="36,21 44,24 36,27" fill="#FF9F1C" stroke={ink} strokeWidth="2.3" strokeLinejoin="round" />
          <circle cx="31" cy="21" r="2.2" fill={ink} />
          <path d="M35 28c0 3-2 4-3 3" stroke="#FF4D3D" strokeWidth="2.8" strokeLinecap="round" />
          {/* 鸡爪 */}
          <path d="M21 39v5m-3 0h6m4-5v5m-3 0h6" stroke="#FF9F1C" strokeWidth="2.5" strokeLinecap="round" />
        </svg>
      );

    case 'rocket':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <path d="M16 32l-6 8 10-4z" fill="#FFBE0B" stroke={ink} strokeWidth="2.2" strokeLinejoin="round" />
          <path d="M24 8c8 2 14 9 14 17l-12 12c-8 0-15-6-17-14L24 8z" fill="#FFFDF7" stroke={ink} strokeWidth="2.5" strokeLinejoin="round" />
          <path d="M24 8c5 1 10 5 12 10l-7 7-10-10 5-7z" fill={color} stroke={ink} strokeWidth="2.4" strokeLinejoin="round" />
          <circle cx="24" cy="24" r="4.2" fill="#38BDF8" stroke={ink} strokeWidth="2.3" />
          <path d="M10 23l-4 7 7-1m12 9l-1 7 7-4" fill="#FF4D3D" stroke={ink} strokeWidth="2.2" strokeLinejoin="round" />
        </svg>
      );

    case 'pancake':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <path d="M24 7v11m-5-4l5 5 5-5" stroke="#FF4D3D" strokeWidth="3" strokeLinecap="round" strokeLinejoin="round" />
          <ellipse cx="24" cy="34" rx="18" ry="6.5" fill="#FFBE0B" stroke={ink} strokeWidth="2.5" />
          <ellipse cx="24" cy="30" rx="17" ry="6" fill="#FFE28A" stroke={ink} strokeWidth="2.5" />
          <circle cx="18" cy="29.5" r="1.8" fill={ink} />
          <circle cx="30" cy="29.5" r="1.8" fill={ink} />
          <path d="M21 31.5c2 1.4 4 1.4 6 0" stroke={ink} strokeWidth="2.1" strokeLinecap="round" fill="none" />
        </svg>
      );

    case 'balloon':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <path d="M24 34c-1 4 3 5 1 9" stroke={ink} strokeWidth="2.3" strokeLinecap="round" fill="none" />
          <ellipse cx="24" cy="21" rx="13" ry="14" fill={color} stroke={ink} strokeWidth="2.5" />
          <path d="M18 14c-2 2-3 5-2 8" stroke="#FFFFFF" strokeWidth="2.6" strokeLinecap="round" fill="none" />
          <polygon points="21,34 27,34 24,37" fill={color} stroke={ink} strokeWidth="2" />
          <path d="M38 9l3-3m0 8h4m-7-9v-3" stroke="#FFBE0B" strokeWidth="2.5" strokeLinecap="round" />
        </svg>
      );

    case 'bomb':
    case 'nuke':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <path d="M28 13c2-5 7-6 10-4" stroke={ink} strokeWidth="2.6" strokeLinecap="round" fill="none" />
          <polygon points="39,6 41,10 45,10 41.5,12.5 43,16 39,14 35.5,16 37,12.5 34,10 37.5,10" fill="#FFBE0B" stroke={ink} strokeWidth="1.8" strokeLinejoin="round" />
          <rect x="20" y="12" width="8" height="6" rx="1.5" fill="#9CA3AF" stroke={ink} strokeWidth="2.4" />
          <circle cx="23" cy="29" r="13" fill="#272421" stroke={ink} strokeWidth="2.5" />
          <circle cx="23" cy="29" r="5" fill={color} stroke={ink} strokeWidth="2" />
          <path d="M16 22c-2 2-3 5-2 7" stroke="#FFFFFF" strokeWidth="2.4" strokeLinecap="round" fill="none" />
        </svg>
      );

    case 'meteor':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <path d="M18 11L39 7 35 28" fill="#FFBE0B" stroke={ink} strokeWidth="2.4" strokeLinejoin="round" />
          <path d="M22 15L36 12 32 26" fill="#FF5A1F" stroke={ink} strokeWidth="2.2" strokeLinejoin="round" />
          <circle cx="20" cy="29" r="11.5" fill="#7C2D12" stroke={ink} strokeWidth="2.6" />
          <circle cx="16" cy="26" r="2.6" fill="#FF9F1C" stroke={ink} strokeWidth="1.8" />
          <circle cx="24" cy="32" r="2" fill="#FF9F1C" stroke={ink} strokeWidth="1.8" />
        </svg>
      );

    case 'cactus':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <path d="M18 41V16a6 6 0 0 1 12 0v25H18z" fill="#22C55E" stroke={ink} strokeWidth="2.5" />
          <path d="M18 28h-4a4 4 0 0 1-4-4v-5a3 3 0 0 1 6 0v3h2" fill="#22C55E" stroke={ink} strokeWidth="2.5" strokeLinejoin="round" />
          <path d="M30 25h4a4 4 0 0 0 4-4v-4a3 3 0 0 0-6 0v2h-2" fill="#22C55E" stroke={ink} strokeWidth="2.5" strokeLinejoin="round" />
          <circle cx="21.5" cy="19" r="1.6" fill={ink} />
          <circle cx="26.5" cy="19" r="1.6" fill={ink} />
          <path d="M22 23c1.5 1.3 2.5 1.3 4 0" stroke={ink} strokeWidth="2" strokeLinecap="round" fill="none" />
          <rect x="14" y="37" width="20" height="5" rx="2" fill="#D97706" stroke={ink} strokeWidth="2.4" />
        </svg>
      );

    case 'present':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <rect x="10" y="20" width="28" height="21" rx="3" fill={color} stroke={ink} strokeWidth="2.5" />
          <rect x="8" y="14" width="32" height="7" rx="2" fill="#FFBE0B" stroke={ink} strokeWidth="2.5" />
          <rect x="21" y="14" width="6" height="27" fill="#FFFDF7" stroke={ink} strokeWidth="2.2" />
          <path d="M24 14c-4-7-11-5-8 0h8zm0 0c4-7 11-5 8 0h-8z" fill="#FFBE0B" stroke={ink} strokeWidth="2.3" strokeLinejoin="round" />
        </svg>
      );

    case 'ghost':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <path d="M12 24a12 12 0 0 1 24 0v16l-4-3-4 3-4-3-4 3-4-3-4 3V24z" fill="#FFFDF7" stroke={ink} strokeWidth="2.5" strokeLinejoin="round" />
          <circle cx="20" cy="22" r="2.5" fill={ink} />
          <circle cx="28" cy="22" r="2.5" fill={ink} />
          <ellipse cx="24" cy="28" rx="3" ry="2.2" fill="#FF4D3D" stroke={ink} strokeWidth="1.8" />
        </svg>
      );

    case 'glove':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <path d="M13 24c0-9 5-13 13-13 7 0 12 4 12 11 0 6-3 10-7 11v6H17v-5c-3-2-4-5-4-10z" fill={color} stroke={ink} strokeWidth="2.5" strokeLinejoin="round" />
          <path d="M13 23c-4 0-5 5-2 8 2 2 5 1 6-1" fill={color} stroke={ink} strokeWidth="2.4" strokeLinecap="round" />
          <rect x="16" y="34" width="16" height="6" rx="2" fill="#FFBE0B" stroke={ink} strokeWidth="2.4" />
        </svg>
      );

    case 'vortex':
    case 'tornado':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <circle cx="24" cy="24" r="16" fill={color} stroke={ink} strokeWidth="2.5" />
          <path d="M24 12a12 12 0 1 1-10 18m4-12a6 6 0 1 1 8 8" stroke="#FFFDF7" strokeWidth="3" strokeLinecap="round" fill="none" />
          <circle cx="24" cy="24" r="4" fill="#181512" />
        </svg>
      );

    case 'spring':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <rect x="11" y="9" width="26" height="6" rx="3" fill={color} stroke={ink} strokeWidth="2.4" />
          <path d="M15 15l18 5-18 5 18 5-18 5" stroke={ink} strokeWidth="3.2" strokeLinecap="round" strokeLinejoin="round" fill="none" />
          <rect x="11" y="35" width="26" height="6" rx="3" fill="#FFBE0B" stroke={ink} strokeWidth="2.4" />
        </svg>
      );

    case 'roulette':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <circle cx="24" cy="24" r="16" fill="#FFBE0B" stroke={ink} strokeWidth="2.5" />
          <circle cx="24" cy="14" r="3" fill="#FFFDF7" stroke={ink} strokeWidth="2" />
          <circle cx="32.5" cy="19" r="3" fill="#FF4D3D" stroke={ink} strokeWidth="2" />
          <circle cx="32.5" cy="29" r="3" fill="#FFFDF7" stroke={ink} strokeWidth="2" />
          <circle cx="24" cy="34" r="3" fill="#FFFDF7" stroke={ink} strokeWidth="2" />
          <circle cx="15.5" cy="29" r="3" fill="#FFFDF7" stroke={ink} strokeWidth="2" />
          <circle cx="15.5" cy="19" r="3" fill="#FFFDF7" stroke={ink} strokeWidth="2" />
          <circle cx="24" cy="24" r="3.5" fill={ink} />
        </svg>
      );

    case 'trophy':
    case 'crown':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <path d="M10 34L8 16l9 7 7-11 7 11 9-7-2 18H10z" fill="#FFBE0B" stroke={ink} strokeWidth="2.5" strokeLinejoin="round" />
          <rect x="10" y="34" width="28" height="6" rx="2" fill={color} stroke={ink} strokeWidth="2.5" />
          <circle cx="24" cy="25" r="2.5" fill="#FF4D3D" stroke={ink} strokeWidth="1.8" />
        </svg>
      );

    case 'skull':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <path d="M12 23a12 12 0 1 1 24 0c0 5-2 8-4 10v6H16v-6c-2-2-4-5-4-10z" fill="#FFFDF7" stroke={ink} strokeWidth="2.5" strokeLinejoin="round" />
          <circle cx="19" cy="23" r="3" fill={color} stroke={ink} strokeWidth="2" />
          <circle cx="29" cy="23" r="3" fill={color} stroke={ink} strokeWidth="2" />
          <path d="M21 34v5m6-5v5" stroke={ink} strokeWidth="2.4" strokeLinecap="round" />
        </svg>
      );

    case 'magnet':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <path d="M12 12v14a12 12 0 0 0 24 0V12h-7v14a5 5 0 0 1-10 0V12h-7z" fill={color} stroke={ink} strokeWidth="2.5" strokeLinejoin="round" />
          <rect x="12" y="10" width="7" height="6" fill="#E5E7EB" stroke={ink} strokeWidth="2.3" />
          <rect x="29" y="10" width="7" height="6" fill="#E5E7EB" stroke={ink} strokeWidth="2.3" />
        </svg>
      );

    case 'scale':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <path d="M24 10v28m-10 0h20M11 16h26" stroke={ink} strokeWidth="2.8" strokeLinecap="round" />
          <path d="M11 16l-5 11h10l-5-11zm26 0l-5 11h10l-5-11z" fill="#FFBE0B" stroke={ink} strokeWidth="2.2" strokeLinejoin="round" />
          <circle cx="24" cy="11" r="3.5" fill={color} stroke={ink} strokeWidth="2.2" />
        </svg>
      );

    case 'freeze':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <circle cx="24" cy="24" r="15" fill="#DBEAFE" stroke={ink} strokeWidth="2.5" />
          <path d="M24 11v26M11 24h26M15 15l18 18M33 15L15 33" stroke={color} strokeWidth="3" strokeLinecap="round" />
          <circle cx="24" cy="24" r="4" fill="#FFFDF7" stroke={ink} strokeWidth="2.2" />
        </svg>
      );

    case 'mute':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <circle cx="24" cy="24" r="15" fill="#FFFDF7" stroke={ink} strokeWidth="2.5" />
          <path d="M15 15l18 18" stroke={color} strokeWidth="4" strokeLinecap="round" />
          <path d="M17 21h5l6-5v16l-6-5h-5z" fill="#FFBE0B" stroke={ink} strokeWidth="2.2" strokeLinejoin="round" />
        </svg>
      );

    case 'shield':
    case 'heart':
    case 'phoenix':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <path d="M24 8l14 5v10c0 9-6 14-14 18-8-4-14-9-14-18V13l14-5z" fill={color} stroke={ink} strokeWidth="2.5" strokeLinejoin="round" />
          <path d="M24 17v12m-6-6h12" stroke="#FFFDF7" strokeWidth="3.5" strokeLinecap="round" />
        </svg>
      );

    case 'bolt':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <polygon points="27,7 12,27 23,27 20,41 36,21 25,21" fill="#FFBE0B" stroke={ink} strokeWidth="2.5" strokeLinejoin="round" />
        </svg>
      );

    case 'shrink':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <circle cx="24" cy="24" r="15" fill="#FCE7F3" stroke={ink} strokeWidth="2.5" />
          <path d="M13 13l7 7m0-5v5h-5M35 35l-7-7m0 5v-5h5" stroke={color} strokeWidth="2.8" strokeLinecap="round" strokeLinejoin="round" />
          <circle cx="24" cy="24" r="3" fill={ink} />
        </svg>
      );

    case 'chain':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <rect x="9" y="18" width="16" height="12" rx="6" fill="none" stroke={color} strokeWidth="4.5" />
          <rect x="9" y="18" width="16" height="12" rx="6" fill="none" stroke={ink} strokeWidth="1.6" />
          <rect x="23" y="18" width="16" height="12" rx="6" fill="none" stroke="#FF4D3D" strokeWidth="4.5" />
          <rect x="23" y="18" width="16" height="12" rx="6" fill="none" stroke={ink} strokeWidth="1.6" />
          <path d="M21 12l3-4 3 4m-3 28l-3-4h6z" fill="#FFBE0B" stroke={ink} strokeWidth="1.8" strokeLinejoin="round" />
        </svg>
      );

    case 'hpswap':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <path d="M10 17c0-4 3-7 6.5-7 2.2 0 4 1.2 5 3 1-1.8 2.8-3 5-3C30 10 33 13 33 17c0 6-11.5 13-11.5 13S10 23 10 17z" fill={color} stroke={ink} strokeWidth="2.4" strokeLinejoin="round" />
          <path d="M14 35h22m-5-5l5 5-5 5M34 31H12m5-5l-5 5 5 5" stroke="#00A878" strokeWidth="2.8" strokeLinecap="round" strokeLinejoin="round" fill="none" />
        </svg>
      );

    case 'doll':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <path d="M14 14h20l-3-5H17z" fill="#B45309" stroke={ink} strokeWidth="2.3" strokeLinejoin="round" />
          <circle cx="24" cy="20" r="6.5" fill="#FDE68A" stroke={ink} strokeWidth="2.4" />
          <path d="M11 28h26M24 26.5v14M18 40l6-6 6 6" stroke={color} strokeWidth="4" strokeLinecap="round" />
          <path d="M11 28h26M24 26.5v14" stroke={ink} strokeWidth="1.6" strokeLinecap="round" />
          <circle cx="21.5" cy="19.5" r="1.4" fill={ink} />
          <circle cx="26.5" cy="19.5" r="1.4" fill={ink} />
        </svg>
      );

    case 'mine':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <ellipse cx="24" cy="31" rx="16" ry="8" fill="#374151" stroke={ink} strokeWidth="2.5" />
          <ellipse cx="24" cy="28" rx="12" ry="5.5" fill="#6B7280" stroke={ink} strokeWidth="2.2" />
          <circle cx="24" cy="24" r="5" fill={color} stroke={ink} strokeWidth="2.2" />
          <path d="M24 9v6m-9 0l4 4m14-4l-4 4" stroke="#FFBE0B" strokeWidth="2.8" strokeLinecap="round" />
        </svg>
      );

    case 'leash':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <path d="M12 34c8-2 10-18 22-18" stroke={color} strokeWidth="4" strokeLinecap="round" fill="none" />
          <circle cx="12" cy="34" r="5.5" fill="#FFBE0B" stroke={ink} strokeWidth="2.4" />
          <circle cx="35" cy="16" r="6.5" fill={color} stroke={ink} strokeWidth="2.4" />
          <path d="M32 16l3 3 4-5" stroke="#FFFDF7" strokeWidth="2.2" strokeLinecap="round" strokeLinejoin="round" fill="none" />
        </svg>
      );

    case 'bagswap':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <rect x="9" y="18" width="14" height="17" rx="3" fill={color} stroke={ink} strokeWidth="2.4" />
          <rect x="25" y="18" width="14" height="17" rx="3" fill="#FFBE0B" stroke={ink} strokeWidth="2.4" />
          <path d="M15 13c4-4 14-4 18 0m-3-3l3 3-4 1M33 39c-4 4-14 4-18 0m3 3l-3-3 4-1" stroke={ink} strokeWidth="2.4" strokeLinecap="round" strokeLinejoin="round" fill="none" />
        </svg>
      );

    case 'clone':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <rect x="10" y="10" width="18" height="22" rx="3" fill="#FFFDF7" stroke={ink} strokeWidth="2.4" />
          <rect x="20" y="16" width="18" height="22" rx="3" fill={color} stroke={ink} strokeWidth="2.4" />
          <path d="M25 27h8m-4-4v8" stroke="#FFFDF7" strokeWidth="2.8" strokeLinecap="round" />
        </svg>
      );

    case 'dice':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <rect x="9" y="9" width="30" height="30" rx="6" fill="#FFFDF7" stroke={ink} strokeWidth="2.6" />
          <circle cx="17" cy="17" r="3.2" fill={color} stroke={ink} strokeWidth="1.6" />
          <circle cx="31" cy="31" r="3.2" fill="#2563EB" stroke={ink} strokeWidth="1.6" />
          <circle cx="31" cy="17" r="2.6" fill={ink} />
          <circle cx="17" cy="31" r="2.6" fill={ink} />
          <circle cx="24" cy="24" r="3" fill="#FF4D3D" />
        </svg>
      );

    case 'keyrain':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <path d="M13 21a7 7 0 0 1 13.5-2.5A6 6 0 1 1 35 28H15a6 6 0 0 1-2-7z" fill="#E0F2FE" stroke={ink} strokeWidth="2.4" strokeLinejoin="round" />
          <circle cx="16" cy="35" r="3" fill="#FFBE0B" stroke={ink} strokeWidth="2" />
          <circle cx="24" cy="39" r="3" fill="#FFBE0B" stroke={ink} strokeWidth="2" />
          <circle cx="32" cy="35" r="3" fill="#FFBE0B" stroke={ink} strokeWidth="2" />
          <path d="M16 29v3m8 1v3m8-7v3" stroke={color} strokeWidth="2.4" strokeLinecap="round" />
        </svg>
      );

    case 'parasite':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <path d="M12 29c0-10 8-16 18-14 5 1 8 5 6 10-2 4-7 4-10 1-2-2-6 0-6 4 0 5-8 5-8-1z" fill={color} stroke={ink} strokeWidth="2.5" strokeLinejoin="round" />
          <circle cx="30" cy="19" r="2.2" fill="#FFBE0B" stroke={ink} strokeWidth="1.5" />
          <circle cx="18" cy="36" r="4" fill="#FFBE0B" stroke={ink} strokeWidth="2.2" />
          <path d="M23 36h13" stroke="#FFBE0B" strokeWidth="2.6" strokeLinecap="round" />
        </svg>
      );

    case 'chaos':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <circle cx="24" cy="24" r="16" fill={color} stroke={ink} strokeWidth="2.5" />
          <path d="M24 8v16l13 9" stroke="#FFBE0B" strokeWidth="3.5" strokeLinecap="round" />
          <path d="M24 24L11 33" stroke="#38BDF8" strokeWidth="3.5" strokeLinecap="round" />
          <circle cx="24" cy="24" r="5" fill="#FFFDF7" stroke={ink} strokeWidth="2.4" />
          <path d="M24 5l-3 5h6z" fill="#FFBE0B" stroke={ink} strokeWidth="1.8" />
        </svg>
      );

    case 'reflect':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <path d="M24 7l15 6-2.5 16L24 41 11.5 29 9 13z" fill={color} stroke={ink} strokeWidth="2.5" strokeLinejoin="round" />
          <path d="M17 20l7-6m-5 15l12-10" stroke="#FFFDF7" strokeWidth="3" strokeLinecap="round" />
          <path d="M18 32c5 3 12 1 14-5" stroke="#FFBE0B" strokeWidth="2.6" strokeLinecap="round" fill="none" />
        </svg>
      );

    case 'exactdice':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <rect x="9" y="10" width="30" height="28" rx="6" fill="#FFFDF7" stroke={ink} strokeWidth="2.5" />
          <rect x="13" y="14" width="22" height="8" rx="2.5" fill={color} stroke={ink} strokeWidth="2" />
          <circle cx="16" cy="30" r="3" fill="#FFBE0B" stroke={ink} strokeWidth="1.8" />
          <circle cx="24" cy="30" r="3" fill="#38BDF8" stroke={ink} strokeWidth="1.8" />
          <circle cx="32" cy="30" r="3" fill="#FF4D3D" stroke={ink} strokeWidth="1.8" />
        </svg>
      );

    case 'trojan':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <rect x="10" y="18" width="28" height="20" rx="4" fill={color} stroke={ink} strokeWidth="2.5" />
          <rect x="21" y="18" width="6" height="20" fill="#FFBE0B" stroke={ink} strokeWidth="2" />
          <circle cx="24" cy="14" r="7" fill="#2A2724" stroke={ink} strokeWidth="2.3" />
          <circle cx="21.5" cy="13.5" r="1.6" fill="#FFFDF7" />
          <circle cx="26.5" cy="13.5" r="1.6" fill="#FFFDF7" />
        </svg>
      );

    case 'tollgate':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <rect x="9" y="14" width="6" height="26" rx="2" fill="#FFBE0B" stroke={ink} strokeWidth="2.3" />
          <rect x="33" y="14" width="6" height="26" rx="2" fill="#FFBE0B" stroke={ink} strokeWidth="2.3" />
          <rect x="7" y="21" width="34" height="7" rx="2" fill="#FF4D3D" stroke={ink} strokeWidth="2.3" />
          <circle cx="24" cy="12" r="5.5" fill={color} stroke={ink} strokeWidth="2.2" />
        </svg>
      );

    case 'movegoal':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <rect x="11" y="21" width="26" height="17" rx="3.5" fill="#FFBE0B" stroke={ink} strokeWidth="2.5" />
          <rect x="9" y="16" width="30" height="7" rx="2.5" fill={color} stroke={ink} strokeWidth="2.3" />
          <circle cx="24" cy="24" r="3" fill="#38BDF8" stroke={ink} strokeWidth="2" />
          <path d="M9 12c6-6 24-6 30 0" stroke="#38BDF8" strokeWidth="2.8" strokeLinecap="round" fill="none" />
        </svg>
      );

    case 'extraturn':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <circle cx="24" cy="24" r="15" fill="#FFBE0B" stroke={ink} strokeWidth="2.5" />
          <circle cx="24" cy="24" r="10.5" fill="#FFFDF7" stroke={ink} strokeWidth="2.2" />
          <path d="M24 17v7h6" stroke={ink} strokeWidth="2.8" strokeLinecap="round" strokeLinejoin="round" fill="none" />
          <circle cx="35" cy="34" r="6" fill={color} stroke={ink} strokeWidth="2.2" />
          <path d="M35 31v6m-3-3h6" stroke="#FFFDF7" strokeWidth="2.2" strokeLinecap="round" />
        </svg>
      );

    case 'wager':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <rect x="9" y="12" width="17" height="24" rx="3.5" fill="#FFFDF7" stroke={ink} strokeWidth="2.4" />
          <rect x="22" y="15" width="17" height="24" rx="3.5" fill={color} stroke={ink} strokeWidth="2.4" />
          <circle cx="24" cy="25" r="6" fill="#FFBE0B" stroke={ink} strokeWidth="2.2" />
        </svg>
      );

    case 'reverse':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <path d="M9 24l15-13v7h15v12H24v7z" fill={color} stroke={ink} strokeWidth="2.5" strokeLinejoin="round" />
          <circle cx="31" cy="24" r="3" fill="#FFBE0B" stroke={ink} strokeWidth="1.8" />
        </svg>
      );

    case 'portal':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <ellipse cx="24" cy="24" rx="14" ry="18" fill={color} stroke={ink} strokeWidth="2.6" />
          <ellipse cx="24" cy="24" rx="9" ry="12" fill="#A855F7" stroke={ink} strokeWidth="2.2" />
          <ellipse cx="24" cy="24" rx="4.5" ry="6.5" fill="#FFFDF7" stroke={ink} strokeWidth="2" />
          <path d="M11 12l4 3m22-3l-4 3m-22 21l4-3m22 3l-4-3" stroke="#FFBE0B" strokeWidth="2.4" strokeLinecap="round" />
        </svg>
      );

    case 'banish':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <rect x="11" y="10" width="26" height="28" rx="4" fill="#FFF8DB" stroke={ink} strokeWidth="2.5" />
          <rect x="8" y="8" width="32" height="5" rx="2" fill="#D97706" stroke={ink} strokeWidth="2.2" />
          <rect x="8" y="35" width="32" height="5" rx="2" fill="#D97706" stroke={ink} strokeWidth="2.2" />
          <path d="M18 20l12 8m0-8l-12 8" stroke={color} strokeWidth="3.2" strokeLinecap="round" />
        </svg>
      );

    case 'shuffle':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <path d="M9 17h9l12 14h9" fill="none" stroke={color} strokeWidth="4" strokeLinecap="round" strokeLinejoin="round" />
          <path d="M9 31h9l12-14h9" fill="none" stroke="#FFBE0B" strokeWidth="4" strokeLinecap="round" strokeLinejoin="round" />
          <polygon points="36,11 43,17 36,23" fill="#FFBE0B" stroke={ink} strokeWidth="2" strokeLinejoin="round" />
          <polygon points="36,25 43,31 36,37" fill={color} stroke={ink} strokeWidth="2" strokeLinejoin="round" />
        </svg>
      );

    case 'swap':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <path d="M11 18h24m-6-6l7 6-7 6" fill="none" stroke={color} strokeWidth="3.4" strokeLinecap="round" strokeLinejoin="round" />
          <path d="M37 30H13m6-6l-7 6 7 6" fill="none" stroke="#06B6D4" strokeWidth="3.4" strokeLinecap="round" strokeLinejoin="round" />
        </svg>
      );

    case 'target':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <circle cx="24" cy="24" r="15" fill="#FFFDF7" stroke={ink} strokeWidth="2.5" />
          <circle cx="24" cy="24" r="10" fill={color} stroke={ink} strokeWidth="2.2" />
          <circle cx="24" cy="24" r="4.5" fill="#FFE27A" stroke={ink} strokeWidth="2" />
          <path d="M24 5v6m0 26v6M5 24h6m26 0h6" stroke={ink} strokeWidth="2.6" strokeLinecap="round" />
        </svg>
      );

    case 'vampire':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <path d="M8 22c4-7 10-8 16-3 6-5 12-4 16 3-5 3-7 7-8 12-4-4-6-4-8-2-2-2-4-2-8 2-1-5-3-9-8-12z" fill="#272421" stroke={ink} strokeWidth="2.4" strokeLinejoin="round" />
          <path d="M18 19l2 6 2-6m4 0l2 6 2-6" fill="#FFFDF7" stroke={ink} strokeWidth="1.8" strokeLinejoin="round" />
          <circle cx="20" cy="15" r="2" fill={color} />
          <circle cx="28" cy="15" r="2" fill={color} />
        </svg>
      );

    case 'coin':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <circle cx="24" cy="24" r="15.5" fill="#FFBE0B" stroke={ink} strokeWidth="2.6" />
          <circle cx="24" cy="24" r="11" fill="#FFE27A" stroke={ink} strokeWidth="2" />
          <path d="M24 16v16m-4-12h6a3 3 0 0 1 0 6h-5a3 3 0 0 0 0 6h7" fill="none" stroke={ink} strokeWidth="2.5" strokeLinecap="round" />
        </svg>
      );

    case 'flame':
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <path d="M24 7c6 7 13 13 13 22a13 13 0 0 1-26 0c0-6 4-11 7-15 0 4 2 6 4 6-1-5 1-10 2-13z" fill={color} stroke={ink} strokeWidth="2.5" strokeLinejoin="round" />
          <path d="M24 21c3 4 6 7 6 11a6 6 0 0 1-12 0c0-4 3-7 6-11z" fill="#FFE27A" stroke={ink} strokeWidth="2.1" strokeLinejoin="round" />
        </svg>
      );

    default:
      return (
        <svg viewBox="0 0 48 48" className="w-full h-full">
          <circle cx="24" cy="24" r="15" fill={color} stroke={ink} strokeWidth="2.5" />
          <polygon points="24,13 27.5,20.5 35.5,21.5 29.5,27 31,35 24,31 17,35 18.5,27 12.5,21.5 20.5,20.5" fill="#FFFDF7" stroke={ink} strokeWidth="2.2" strokeLinejoin="round" />
        </svg>
      );
  }
}

export function ItemIconBadge({
  id,
  iconKey,
  color,
  hasCustomIcon,
  iconVersion = 0,
  size = 'md',
}: ItemIconBadgeProps) {
  const [imgFailed, setImgFailed] = useState(false);

  useEffect(() => {
    setImgFailed(false);
  }, [id, iconVersion, hasCustomIcon]);

  const dims =
    size === 'sm'
      ? 'w-10 h-10 rounded-xl p-1'
      : size === 'lg'
        ? 'w-16 h-16 rounded-2xl p-1.5'
        : 'w-13 h-13 rounded-2xl p-1';

  if (hasCustomIcon && !imgFailed) {
    return (
      <div
        className={`${dims} relative shrink-0 overflow-hidden border-2 border-[#181512] bg-[#FFFDF8] shadow-[2px_2px_0_#181512] flex items-center justify-center`}
      >
        <img
          src={`/api/items/${id}/icon?v=${iconVersion}`}
          alt={`item-${id}`}
          onError={() => setImgFailed(true)}
          className="w-full h-full object-cover rounded-lg"
        />
      </div>
    );
  }

  return (
    <div
      className={`${dims} relative shrink-0 border-2 border-[#181512] shadow-[2px_2px_0_#181512] flex items-center justify-center`}
      style={{ backgroundColor: '#FFFDF8' }}
    >
      <StickerSvg iconKey={iconKey} color={color} />
    </div>
  );
}
