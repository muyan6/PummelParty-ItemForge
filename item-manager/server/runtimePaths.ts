import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

export interface RuntimePaths {
  packaged: boolean;
  appRoot: string;
  resourcesDir: string;
  distDir: string;
  payloadDir: string;
  payloadPkgPath: string | null;
  bundledDllPath: string;
  bundledIconsDir: string;
  dataDir: string;
}

function getModuleDir(): string {
  // CJS bundle (Node SEA) provides __dirname; ESM dev/tsx uses import.meta.url.
  if (typeof __dirname === 'string' && __dirname) {
    return __dirname;
  }
  try {
    return path.dirname(fileURLToPath(import.meta.url));
  } catch {
    return path.dirname(process.execPath);
  }
}

export function resolveRuntimePaths(): RuntimePaths {
  const packaged =
    process.env.ITEMFORGE_PACKAGED === '1' ||
    Boolean(process.env.ITEMFORGE_RESOURCES_DIR);

  const exeDir = path.dirname(process.execPath);
  const modDir = getModuleDir();
  const devProjectRoot = path.resolve(modDir, '..');

  const appRoot = packaged ? exeDir : devProjectRoot;
  const resourcesDir = process.env.ITEMFORGE_RESOURCES_DIR
    ? path.resolve(process.env.ITEMFORGE_RESOURCES_DIR)
    : packaged
      ? path.join(exeDir, 'resources')
      : devProjectRoot;

  const distDir = process.env.ITEMFORGE_DIST_DIR
    ? path.resolve(process.env.ITEMFORGE_DIST_DIR)
    : packaged
      ? path.join(resourcesDir, 'dist')
      : path.join(devProjectRoot, 'dist');

  const payloadPkgCandidate = path.join(resourcesDir, 'payload.ifpkg');
  const payloadPkgPath =
    !process.env.ITEMFORGE_PAYLOAD_DIR && packaged && fs.existsSync(payloadPkgCandidate)
      ? payloadPkgCandidate
      : null;

  const payloadDir = process.env.ITEMFORGE_PAYLOAD_DIR
    ? path.resolve(process.env.ITEMFORGE_PAYLOAD_DIR)
    : packaged
      ? path.join(resourcesDir, 'payload')
      : path.resolve(devProjectRoot, '..', 'ItemForge-Pack', 'payload');

  const bundledDllPath = process.env.ITEMFORGE_DLL_PATH
    ? path.resolve(process.env.ITEMFORGE_DLL_PATH)
    : packaged
      ? path.join(payloadDir, 'ItemForge', 'ItemForge.dll')
      : path.resolve(devProjectRoot, '..', 'pummel_re', 'ItemForge', 'ItemForge.dll');

  const bundledIconsDir = process.env.ITEMFORGE_ICONS_DIR
    ? path.resolve(process.env.ITEMFORGE_ICONS_DIR)
    : path.join(payloadDir, 'ItemForge', 'icons');

  let dataDir: string;
  if (process.env.ITEMFORGE_DATA_DIR) {
    dataDir = path.resolve(process.env.ITEMFORGE_DATA_DIR);
  } else if (packaged) {
    const portableFlag = path.join(exeDir, 'portable.flag');
    const appData = process.env.APPDATA || process.env.LOCALAPPDATA;
    dataDir =
      fs.existsSync(portableFlag) || !appData
        ? path.join(exeDir, 'data')
        : path.join(appData, 'ItemForgeStudio', 'data');
  } else {
    dataDir = path.join(devProjectRoot, 'data');
  }

  return {
    packaged,
    appRoot,
    resourcesDir,
    distDir,
    payloadDir,
    payloadPkgPath,
    bundledDllPath,
    bundledIconsDir,
    dataDir,
  };
}
