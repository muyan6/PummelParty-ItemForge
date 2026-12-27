import fs from 'node:fs/promises';
import path from 'node:path';
import { createCipheriv, createHash, randomBytes } from 'node:crypto';
import { execFileSync, spawnSync } from 'node:child_process';
import { existsSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import esbuild from 'esbuild';
import JavaScriptObfuscator from 'javascript-obfuscator';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const managerRoot = path.resolve(__dirname, '..');
const repoRoot = path.resolve(managerRoot, '..');
const payloadSrcDir = path.join(repoRoot, 'ItemForge-Pack', 'payload');
const shellDir = path.join(managerRoot, 'desktop-shell');
const webview2Dir = path.join(shellDir, 'webview2');
const buildTmpDir = path.join(managerRoot, 'build-release');
const version = '1.3.2';
const releaseRepoBase = 'https://gitee.com/huasjj/pummel-toybox-release';
const releaseRoot = path.join(repoRoot, 'release');
const outDir = path.join(releaseRoot, `ItemForgeStudio-v${version}-win64`);
const outSetupExe = path.join(releaseRoot, `ItemForgeStudio_${version}_x64-setup.exe`);
const outPayloadPkg = path.join(releaseRoot, `ItemForge-Payload_${version}.ifpkg`);
const outLatestJson = path.join(releaseRoot, 'latest.json');

const MIME_MAP = {
  '.html': 'text/html; charset=utf-8',
  '.js': 'application/javascript; charset=utf-8',
  '.css': 'text/css; charset=utf-8',
  '.svg': 'image/svg+xml',
  '.png': 'image/png',
  '.json': 'application/json',
  '.ico': 'image/x-icon',
};

function run(cmd, args, cwd = managerRoot) {
  console.log(`\n> ${cmd} ${args.join(' ')}`);
  execFileSync(cmd, args, {
    cwd,
    stdio: 'inherit',
    shell: process.platform === 'win32' && (cmd === 'pnpm' || cmd === 'npx' || cmd.endsWith('.cmd')),
  });
}

async function copyDirFiltered(src, dst, filterFn = () => true, root = src) {
  await fs.mkdir(dst, { recursive: true });
  const entries = await fs.readdir(src, { withFileTypes: true });
  for (const entry of entries) {
    const s = path.join(src, entry.name);
    const d = path.join(dst, entry.name);
    const relPosix = path.relative(root, s).replace(/\\/g, '/');
    if (!filterFn(relPosix, entry)) continue;
    if (entry.isDirectory()) {
      await copyDirFiltered(s, d, filterFn, root);
    } else if (entry.isFile()) {
      await fs.copyFile(s, d);
    }
  }
}

async function listFilesRecursive(dir) {
  const out = [];
  const walk = async (cur) => {
    const entries = await fs.readdir(cur, { withFileTypes: true });
    for (const e of entries) {
      const full = path.join(cur, e.name);
      if (e.isDirectory()) await walk(full);
      else if (e.isFile()) out.push(full);
    }
  };
  await walk(dir);
  return out;
}

async function sha256File(filePath) {
  const buf = await fs.readFile(filePath);
  return createHash('sha256').update(buf).digest('hex');
}

/** AES-256-GCM 载荷加密（与 server/cryptoVault.ts 比特级一致） */
function encryptIfPkg(plainZip) {
  const p1 = Buffer.from([0x49, 0x46, 0x50, 0x4b, 0x73, 0x2a, 0x91, 0xe4]);
  const p2 = Buffer.from([0x18, 0xc7, 0x5d, 0x0b, 0xfa, 0x62, 0x39, 0x8e]);
  const p3 = Buffer.from('ItemForge::v121::VaultKey', 'utf8');
  const key = createHash('sha256').update(Buffer.concat([p1, p3, p2])).digest();
  const iv = randomBytes(12);
  const cipher = createCipheriv('aes-256-gcm', key, iv);
  const enc = Buffer.concat([cipher.update(plainZip), cipher.final()]);
  const tag = cipher.getAuthTag();
  return Buffer.concat([Buffer.from('IFPK1', 'ascii'), iv, tag, enc]);
}

/** 将 128x128 PNG 封装为标准 Windows PNG-in-ICO (.ico)，用于 EXE 与安装程序图标 */
async function buildIcoFromPng(pngPath, icoPath) {
  const pngBytes = await fs.readFile(pngPath);
  const header = Buffer.alloc(6 + 16);
  header.writeUInt16LE(0, 0);
  header.writeUInt16LE(1, 2);
  header.writeUInt16LE(1, 4);
  header.writeUInt8(128, 6);
  header.writeUInt8(128, 7);
  header.writeUInt8(0, 8);
  header.writeUInt8(0, 9);
  header.writeUInt16LE(1, 10);
  header.writeUInt16LE(32, 12);
  header.writeUInt32LE(pngBytes.length, 14);
  header.writeUInt32LE(22, 18);
  await fs.writeFile(icoPath, Buffer.concat([header, pngBytes]));
}

async function resolveMakensis() {
  const candidates = [
    process.env.MAKENSIS_PATH,
    path.join(process.env.LOCALAPPDATA || '', 'tauri', 'NSIS', 'makensis.exe'),
    'C:\\Program Files (x86)\\NSIS\\makensis.exe',
    'C:\\Program Files\\NSIS\\makensis.exe',
  ].filter(Boolean);
  for (const c of candidates) {
    try {
      await fs.access(c);
      return c;
    } catch {
      // Try next
    }
  }
  throw new Error('未找到 makensis.exe（已检查 %LOCALAPPDATA%\\tauri\\NSIS 与 Program Files\\NSIS）');
}

function assertNoPlaintext(buf, label, needles) {
  for (const needle of needles) {
    const u8 = Buffer.from(needle, 'utf8');
    const u16 = Buffer.from(needle, 'utf16le');
    if (buf.includes(u8) || buf.includes(u16)) {
      throw new Error(`[HardeningGate] 明文泄露拦截：${label} 中仍包含明文 "${needle}"！`);
    }
  }
}

function runWorkspaceGate(phase) {
  if (process.env.SKIP_WORKSPACE_GATE === '1') {
    console.warn(`[gate] 已设置 SKIP_WORKSPACE_GATE=1，跳过 ${phase} 工作区门禁`);
    return;
  }
  const wsRoot = path.resolve(repoRoot, '..');
  const wsScript = path.join(wsRoot, '_toolkit', 'workspace.py');
  const catalogPath = path.join(wsRoot, '_workspace', 'projects.json');
  if (!existsSync(wsScript) || !existsSync(catalogPath)) {
    console.log(`[gate] 独立目录模式（未检测到所属工作区），跳过 ${phase} 工作区门禁`);
    return;
  }
  const py = process.env.PYTHON || 'python';
  const env = { ...process.env, PYTHONUTF8: '1', PYTHONDONTWRITEBYTECODE: '1' };
  const args =
    phase === 'pre-pack'
      ? ['-B', '-X', 'utf8', wsScript, 'release', '--code-only', 'party']
      : [
          '-I',
          '-B',
          '-X',
          'utf8',
          path.join(wsRoot, '_toolkit', 'release', 'verify_release.py'),
          'party',
          '--root',
          repoRoot,
          '--version',
          version,
          '--require-all',
          '--dll-dir',
          path.join(payloadSrcDir, 'ItemForge'),
        ];
  const res = spawnSync(py, args, { cwd: wsRoot, env, encoding: 'utf8' });
  if (res.error) {
    throw new Error(`[gate] 无法执行工作区 ${phase} 校验 (${py}): ${res.error.message}`);
  }
  if (res.status !== 0) {
    const detail = `${res.stdout || ''}\n${res.stderr || ''}`.trim();
    throw new Error(`[gate] 工作区 ${phase} 门禁未通过：\n${detail}`);
  }
  console.log(`[gate] 工作区 ${phase} 门禁通过`);
}

async function main() {
  const flags = new Set(process.argv.slice(2).filter((arg) => arg.startsWith('--')));
  const preflightOnly = flags.has('--preflight-only');
  const verifyPackOnly = flags.has('--verify-pack-only');
  console.log(`=== Building ItemForge Studio v${version} 4-Layer Hardened Single-File Release ===`);
  if (verifyPackOnly) {
    runWorkspaceGate('post-pack');
    console.log('[gate] --verify-pack-only 完成');
    return;
  }

  // 0. Pre-release consistency & Layer 1/2 DLL hardening gate
  const parityPairs = [
    ['pummel_re/ItemForge/ItemForge.dll', 'ItemForge-Pack/payload/ItemForge/ItemForge.dll'],
    ['pummel_re/ItemForge/items.json', 'ItemForge-Pack/payload/ItemForge/items.json'],
    ['pummel_re/ItemForge/config.json', 'ItemForge-Pack/payload/ItemForge/config.json'],
  ];
  for (const [srcRel, dstRel] of parityPairs) {
    const srcHash = await sha256File(path.join(repoRoot, srcRel));
    const dstHash = await sha256File(path.join(repoRoot, dstRel));
    if (srcHash !== dstHash) {
      throw new Error(`发版一致性门禁失败：${srcRel} (${srcHash.slice(0, 12)}) 与 ${dstRel} (${dstHash.slice(0, 12)}) 不一致，请先同步后再打包！`);
    }
  }
  const dllBytes = await fs.readFile(path.join(repoRoot, 'pummel_re/ItemForge/ItemForge.dll'));
  assertNoPlaintext(dllBytes, 'ItemForge.dll', ['903635610', 'TurnStatusManager']);
  if (dllBytes.includes(Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]))) {
    throw new Error('[HardeningGate] ItemForge.dll 内检测到未加密的原始 PNG 文件头！');
  }
  console.log('[gate] Source/payload parity & Layer 1/2 DLL hardening verified.');
  runWorkspaceGate('pre-pack');
  if (preflightOnly) {
    console.log('[gate] --preflight-only 完成，未执行打包');
    return;
  }

  // 1. Build frontend dist/ and obfuscate JS bundles into in-memory map (zero dist/ on disk)
  run('pnpm', ['run', 'build'], managerRoot);
  await fs.rm(buildTmpDir, { recursive: true, force: true });
  await fs.mkdir(buildTmpDir, { recursive: true });

  const distObfDir = path.join(buildTmpDir, 'dist-obf');
  await copyDirFiltered(path.join(managerRoot, 'dist'), distObfDir);
  const distFiles = await listFilesRecursive(distObfDir);
  const embeddedDistMap = {};

  for (const full of distFiles) {
    const relPosix = path.relative(distObfDir, full).replace(/\\/g, '/');
    const ext = path.extname(full).toLowerCase();
    let contentBuf = await fs.readFile(full);
    if (ext === '.js') {
      console.log(`[obf] Obfuscating frontend bundle: ${relPosix} (${(contentBuf.length / 1024).toFixed(1)} KB)...`);
      const obfResult = JavaScriptObfuscator.obfuscate(contentBuf.toString('utf8'), {
        compact: true,
        controlFlowFlattening: false,
        deadCodeInjection: false,
        debugProtection: false,
        disableConsoleOutput: false,
        identifierNamesGenerator: 'hexadecimal',
        renameGlobals: false,
        selfDefending: false,
        simplify: true,
        splitStrings: true,
        splitStringsChunkLength: 5,
        stringArray: true,
        stringArrayCallsTransform: true,
        stringArrayEncoding: ['base64'],
        stringArrayIndexShift: true,
        stringArrayRotate: true,
        stringArrayShuffle: true,
        stringArrayThreshold: 1,
        target: 'browser',
      });
      const obfCode = obfResult.getObfuscatedCode();
      contentBuf = Buffer.from(obfCode, 'utf8');
      assertNoPlaintext(contentBuf, `dist/${relPosix}`, ['903635610', 'huasjj', 'qm.qq.com']);
    }
    embeddedDistMap[relPosix] = {
      mime: MIME_MAP[ext] ?? 'application/octet-stream',
      b64: contentBuf.toString('base64'),
    };
  }
  console.log(`[obf] Packed ${Object.keys(embeddedDistMap).length} embedded frontend assets into memory map.`);

  // 2. Bundle backend server -> obfuscate CJS -> prepend embedded frontend map
  const serverRawPath = path.join(buildTmpDir, 'server.raw.cjs');
  await esbuild.build({
    entryPoints: [path.join(managerRoot, 'server', 'index.ts')],
    bundle: true,
    platform: 'node',
    format: 'cjs',
    target: 'node24',
    outfile: serverRawPath,
    minify: true,
    legalComments: 'none',
    drop: ['debugger'],
    sourcemap: false,
  });

  const rawServerCode = await fs.readFile(serverRawPath, 'utf8');
  console.log(`[obf] Obfuscating backend SEA bundle (${(rawServerCode.length / 1024).toFixed(1)} KB)...`);
  const obfServerCode = JavaScriptObfuscator.obfuscate(rawServerCode, {
    compact: true,
    controlFlowFlattening: false,
    deadCodeInjection: false,
    debugProtection: false,
    disableConsoleOutput: false,
    identifierNamesGenerator: 'hexadecimal',
    ignoreImports: true,
    renameGlobals: false,
    selfDefending: false,
    simplify: true,
    splitStrings: true,
    splitStringsChunkLength: 5,
    stringArray: true,
    stringArrayCallsTransform: true,
    stringArrayEncoding: ['base64'],
    stringArrayIndexShift: true,
    stringArrayRotate: true,
    stringArrayShuffle: true,
    stringArrayThreshold: 1,
    target: 'node',
  }).getObfuscatedCode();
  assertNoPlaintext(Buffer.from(obfServerCode, 'utf8'), 'server.obf.cjs', ['903635610', 'huasjj', 'qm.qq.com', 'ItemForge::v121::VaultKey']);

  const serverBundlePath = path.join(buildTmpDir, 'server.cjs');
  await fs.writeFile(
    serverBundlePath,
    `globalThis.__ITEMFORGE_EMBEDDED_DIST__=${JSON.stringify(embeddedDistMap)};\n${obfServerCode}`,
    'utf8'
  );

  // 3. Build Node 24 SEA executable ItemForgeServer.exe
  const seaBlobPath = path.join(buildTmpDir, 'sea-prep.blob');
  const seaConfigPath = path.join(buildTmpDir, 'sea-config.json');
  await fs.writeFile(
    seaConfigPath,
    JSON.stringify(
      {
        main: serverBundlePath,
        output: seaBlobPath,
        disableExperimentalSEAWarning: true,
        useCodeCache: false,
      },
      null,
      2
    ),
    'utf8'
  );
  run(process.execPath, ['--experimental-sea-config', seaConfigPath], buildTmpDir);

  const serverExePath = path.join(buildTmpDir, 'ItemForgeServer.exe');
  await fs.copyFile(process.execPath, serverExePath);
  const postjectBin = path.join(
    managerRoot,
    'node_modules',
    '.bin',
    process.platform === 'win32' ? 'postject.cmd' : 'postject'
  );
  run(
    postjectBin,
    [
      serverExePath,
      'NODE_SEA_BLOB',
      seaBlobPath,
      '--sentinel-fuse',
      'NODE_SEA_FUSE_fce680ab2cc467b6e072b8b5df1996b2',
      '--overwrite',
    ],
    buildTmpDir
  );
  const serverExeHash = await sha256File(serverExePath);
  assertNoPlaintext(await fs.readFile(serverExePath), 'ItemForgeServer.exe', ['903635610', 'huasjj', 'qm.qq.com', 'ItemForge::v121::VaultKey']);
  console.log(`[sea] ItemForgeServer.exe hardened & verified: ${serverExeHash.slice(0, 16)}...`);

  // 4. Build Layer 4 AES-256-GCM Encrypted Hardened Payload (.ifpkg) — ZERO naked items.json & ZERO 48 naked PNGs!
  const hardenedPayloadDir = path.join(buildTmpDir, 'hardened-payload');
  await copyDirFiltered(payloadSrcDir, hardenedPayloadDir, (relPosix) => {
    if (relPosix === 'ItemForge/items.json') return false;
    if (relPosix === 'ItemForge/icons' || relPosix.startsWith('ItemForge/icons/')) return false;
    return true;
  });
  const hardenedPayloadFiles = await listFilesRecursive(hardenedPayloadDir);
  if (hardenedPayloadFiles.length !== 32) {
    throw new Error(`Expected 32 hardened payload files (81 - 1 items.json - 48 icons), found ${hardenedPayloadFiles.length}`);
  }
  const tmpPayloadZip = path.join(buildTmpDir, 'hardened-payload.zip');
  run(
    'powershell.exe',
    [
      '-NoLogo',
      '-NoProfile',
      '-NonInteractive',
      '-Command',
      `Compress-Archive -Path '${hardenedPayloadDir.replace(/'/g, "''")}\\*' -DestinationPath '${tmpPayloadZip.replace(/'/g, "''")}' -CompressionLevel Optimal -Force`,
    ],
    buildTmpDir
  );
  const plainZipBytes = await fs.readFile(tmpPayloadZip);
  const encryptedPkgBytes = encryptIfPkg(plainZipBytes);
  if (!encryptedPkgBytes.subarray(0, 5).equals(Buffer.from('IFPK1', 'ascii'))) {
    throw new Error('[HardeningGate] .ifpkg 魔数校验失败！');
  }
  const payloadPkgPath = path.join(buildTmpDir, 'payload.ifpkg');
  await fs.writeFile(payloadPkgPath, encryptedPkgBytes);
  const payloadPkgHash = await sha256File(payloadPkgPath);
  console.log(`[vault] Hardened payload.ifpkg encrypted (${hardenedPayloadFiles.length} files, ${(encryptedPkgBytes.length / 1024).toFixed(1)} KB, sha=${payloadPkgHash.slice(0, 16)}...)`);

  // 5. Generate BuildIntegrity.g.cs + compile & obfuscate native Edge WebView2 shell (ItemForgeStudio.exe)
  const appIcoPath = path.join(shellDir, 'app.ico');
  await buildIcoFromPng(path.join(payloadSrcDir, 'ItemForge', 'icons', '900000001.png'), appIcoPath);

  const integrityCsPath = path.join(buildTmpDir, 'BuildIntegrity.g.cs');
  await fs.writeFile(
    integrityCsPath,
    `namespace ItemForgeStudioHost
{
    internal static class BuildIntegrity
    {
        public static readonly string ExpectedServerSha256 = "${serverExeHash}";
        public static readonly string ExpectedPayloadPkgSha256 = "${payloadPkgHash}";
    }
}
`,
    'utf8'
  );

  const cscExe = 'C:\\Windows\\Microsoft.NET\\Framework64\\v4.0.30319\\csc.exe';
  const wvCore = path.join(webview2Dir, 'Microsoft.Web.WebView2.Core.dll');
  const wvWinForms = path.join(webview2Dir, 'Microsoft.Web.WebView2.WinForms.dll');
  const wvLoader = path.join(webview2Dir, 'WebView2Loader.dll');
  const cecilDll = path.join(repoRoot, 'pummel_re', 'Mono.Cecil.dll');
  const obfCs = path.join(repoRoot, 'pummel_re', 'ItemForge', 'ForgeObfuscator.cs');
  for (const dep of [cscExe, wvCore, wvWinForms, wvLoader, cecilDll, obfCs]) {
    await fs.access(dep);
  }

  const shellRawExePath = path.join(buildTmpDir, 'ItemForgeStudio.raw.exe');
  run(
    cscExe,
    [
      '/nologo',
      '/codepage:65001',
      '/target:winexe',
      '/platform:x64',
      '/optimize+',
      `/win32icon:${appIcoPath}`,
      `/out:${shellRawExePath}`,
      '/r:System.Windows.Forms.dll',
      '/r:System.Drawing.dll',
      `/r:${wvCore}`,
      `/r:${wvWinForms}`,
      path.join(shellDir, 'ItemForgeStudio.cs'),
      integrityCsPath,
    ],
    shellDir
  );

  // Compile ForgeObfuscator.exe and obfuscate ItemForgeStudio.exe (encrypts strings + SHA-256 constants + symbols)
  const obfToolExe = path.join(buildTmpDir, 'ForgeObfuscator.exe');
  await fs.copyFile(cecilDll, path.join(buildTmpDir, 'Mono.Cecil.dll'));
  run(
    cscExe,
    ['/nologo', '/codepage:65001', '/optimize+', `/r:${cecilDll}`, `/out:${obfToolExe}`, obfCs],
    buildTmpDir
  );
  const shellExePath = path.join(buildTmpDir, 'ItemForgeStudio.exe');
  run(obfToolExe, ['obfuscate', shellRawExePath, shellExePath, webview2Dir], buildTmpDir);

  assertNoPlaintext(await fs.readFile(shellExePath), 'ItemForgeStudio.exe', [
    '903635610',
    serverExeHash.slice(0, 24),
    payloadPkgHash.slice(0, 24),
    'VerifyRuntimeIntegrity',
  ]);
  console.log('[obf] ItemForgeStudio.exe IL obfuscation + string/hash encryption verified.');

  // 6. Stage ultra-clean 6-file installation directory (ZERO resources/dist, ZERO resources/payload!)
  await fs.rm(outDir, { recursive: true, force: true });
  await fs.rm(outSetupExe, { force: true });
  await fs.rm(outPayloadPkg, { force: true });
  await fs.rm(outLatestJson, { force: true });
  // Clean old v1.2.0 / v5.0.3 artifacts
  for (const legacy of [
    'ItemForgeStudio-v1.2.0-win64',
    'ItemForgeStudio_1.2.0_x64-setup.exe',
    'ItemForge-Payload_1.2.0.zip',
    'ItemForgeStudio-v5.0.3-win64',
    'ItemForgeStudio_5.0.3_x64-setup.exe',
    'ItemForge-Payload_5.0.3.zip',
  ]) {
    await fs.rm(path.join(releaseRoot, legacy), { recursive: true, force: true });
  }
  await fs.mkdir(path.join(outDir, 'resources'), { recursive: true });

  await fs.copyFile(shellExePath, path.join(outDir, 'ItemForgeStudio.exe'));
  await fs.copyFile(wvCore, path.join(outDir, 'Microsoft.Web.WebView2.Core.dll'));
  await fs.copyFile(wvWinForms, path.join(outDir, 'Microsoft.Web.WebView2.WinForms.dll'));
  await fs.copyFile(wvLoader, path.join(outDir, 'WebView2Loader.dll'));
  await fs.copyFile(serverExePath, path.join(outDir, 'ItemForgeServer.exe'));
  await fs.copyFile(payloadPkgPath, path.join(outDir, 'resources', 'payload.ifpkg'));

  // 7. Automated Staging Hardening Gate
  const stagedFiles = await listFilesRecursive(outDir);
  if (stagedFiles.length !== 6) {
    throw new Error(`[HardeningGate] 预期安装目录仅含 6 个受管二进制文件，实际为 ${stagedFiles.length} 个！`);
  }
  for (const f of stagedFiles) {
    const ext = path.extname(f).toLowerCase();
    if (['.js', '.ts', '.tsx', '.cs', '.png', '.json', '.html', '.css', '.map'].includes(ext)) {
      throw new Error(`[HardeningGate] 安装目录泄露了明文资源：${f}`);
    }
  }
  console.log('[gate] Staged installation directory verified: strictly 6 files, 0 plaintext web/icon/json assets.');

  // 8. Build single-file NSIS setup executable (ItemForgeStudio_1.3.2_x64-setup.exe)
  const makensis = await resolveMakensis();
  const nsiScript = path.join(shellDir, 'installer.nsi');
  run(
    makensis,
    [
      '/INPUTCHARSET',
      'UTF8',
      `/DSOURCE_DIR=${outDir}`,
      `/DOUT_FILE=${outSetupExe}`,
      `/DICON_FILE=${appIcoPath}`,
      nsiScript,
    ],
    shellDir
  );

  // Publish identical encrypted .ifpkg as Gitee hot-update artifact
  await fs.copyFile(payloadPkgPath, outPayloadPkg);

  // 9. Write latest.json & SHA256SUMS.txt
  const setupHash = await sha256File(outSetupExe);
  const dllHash = await sha256File(path.join(hardenedPayloadDir, 'ItemForge', 'ItemForge.dll'));
  const latestManifest = {
    appVersion: version,
    modVersion: version,
    releasedAt: new Date().toISOString().slice(0, 10),
    changelog: [
      '彻底根治「移走宝箱（move_goal）」在非官方创意工坊及常规地图上镜头拉远后永久卡死（等待十分钟无法恢复）：新增 DoActionSimple(FinishedPlacingChest) 与 BoardPlayer.FinishCurrentInteraction 双重空栈守卫，消除原生 ActionSpawnGoal 末尾对空交互栈 Pop() 抛异常跳出 FinishCurrentAction 导致的动作队列永久锁死，并同步补全底部按键条恢复与假宝箱图交互租约延长（最长 90s）',
      '彻底根治收费站栏杆 3D 模型（及地雷、大富翁领地、流动黑市、爆炸/弹道/飞钥匙特效）渗入小游戏：新增 DisableBoard(bool) Harmony 补丁与 Forge_BoardPropsRoot 棋盘世界 3D 容器，切小游戏自动整组隐藏世界物件、截断自定义音效/横幅与异步协程并关闭残留弹窗；颁奖典礼（DisableBoard(true)）同步暂隐玩家自定义挂件/变鸡/隐身/巨人体型，杜绝颁奖台穿帮',
      '全量兼容 Steam 创意工坊自定义俯视/低角镜头：收口全代码 16 处硬编码 44°~50° 镜头改写，统一经 BoardCameraDirector 按地图原生/工坊默认镜距与俯角（支持至 88°）做相对聚焦并在倒车/移宝箱/脱困后自动还原',
      '新增 24 项纯逻辑无头单测（共 134/134 通过）、36/36 Harmony + Assembly-CSharp IL 零未解析引用契约门禁及 7 条防回归静态门禁',
    ],
    appDownloadUrl: `${releaseRepoBase}/releases/download/v${version}/ItemForgeStudio_${version}_x64-setup.exe`,
    appSha256: setupHash,
    payloadDownloadUrl: `${releaseRepoBase}/releases/download/v${version}/ItemForge-Payload_${version}.ifpkg`,
    payloadSha256: payloadPkgHash,
    forceUpdate: true,
    community: {
      qqGroup: '903635610',
      joinUrl: 'https://qm.qq.com/q/9zBi43SJLG',
      passcodeSha256: '3e4ad1cbdbaab414805af236bfeba513c91c989d87632b7faf7b64acd435a8c9',
      notice: '加入交流群 903635610 反馈 Bug 或投稿你的整蛊道具脑洞！进群看公告输入暗号可永久关闭弹窗。',
    },
  };
  await fs.writeFile(outLatestJson, JSON.stringify(latestManifest, null, 2) + '\n', 'utf8');
  const latestJsonHash = await sha256File(outLatestJson);

  await fs.writeFile(
    path.join(releaseRoot, 'SHA256SUMS.txt'),
    [
      `${setupHash}  ItemForgeStudio_${version}_x64-setup.exe`,
      `${payloadPkgHash}  ItemForge-Payload_${version}.ifpkg`,
      `${dllHash}  ItemForge.dll`,
      `${latestJsonHash}  latest.json`,
    ].join('\r\n') + '\r\n',
    'utf8'
  );

  await fs.rm(buildTmpDir, { recursive: true, force: true });
  runWorkspaceGate('post-pack');

  const setupStat = await fs.stat(outSetupExe);
  const payloadPkgStat = await fs.stat(outPayloadPkg);
  console.log('\n=== 4-LAYER HARDENED RELEASE BUILD COMPLETE ===');
  console.log(`Installer EXE  : ${outSetupExe} (${(setupStat.size / 1024 / 1024).toFixed(2)} MB)`);
  console.log(`Installer SHA  : ${setupHash}`);
  console.log(`Payload IFPKG  : ${outPayloadPkg} (${(payloadPkgStat.size / 1024 / 1024).toFixed(2)} MB)`);
  console.log(`Payload SHA    : ${payloadPkgHash}`);
  console.log(`Manifest JSON  : ${outLatestJson}`);
  console.log(`Staged Files   : ${stagedFiles.length} (0 plaintext dist/icon/json)`);
}

main().catch((err) => {
  console.error('[build-release] FAILED:', err);
  process.exit(1);
});
