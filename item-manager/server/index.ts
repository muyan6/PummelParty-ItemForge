import type { AddressInfo } from 'node:net';
import { serve } from '@hono/node-server';
import { createApp } from './app.js';
import { WorkspaceStorage } from './storage.js';
import { GameSyncService } from './gameSync.js';
import { resolveRuntimePaths } from './runtimePaths.js';
import { RemoteUpdateService } from './remoteUpdate.js';
import { ensureUnpackedBundledPayload } from './cryptoVault.js';

const runtime = resolveRuntimePaths();
const requestedPort = process.env.PORT !== undefined ? Number(process.env.PORT) : 4788;
const parentPid = process.env.ITEMFORGE_PARENT_PID ? Number(process.env.ITEMFORGE_PARENT_PID) : 0;

const storage = new WorkspaceStorage({ dataDir: runtime.dataDir });
const gameSync = new GameSyncService(storage, {
  bundledDllPath: runtime.bundledDllPath,
  bundledIconsDir: runtime.bundledIconsDir,
  bundledPayloadDir: runtime.payloadDir,
});
const remoteUpdate = new RemoteUpdateService({ dataDir: runtime.dataDir });
const app = createApp({ storage, gameSync, remoteUpdate, distDir: runtime.distDir });

function startParentWatchdog(): void {
  if (!Number.isInteger(parentPid) || parentPid <= 0) return;
  const timer = setInterval(() => {
    try {
      process.kill(parentPid, 0);
    } catch {
      clearInterval(timer);
      process.exit(0);
    }
  }, 2000);
  timer.unref();
}

function listenWithFallback(port: number, allowFallback: boolean): void {
  const server = serve({ fetch: app.fetch, port, hostname: '127.0.0.1' }, (info) => {
    const boundPort = typeof info === 'object' && info ? info.port : (server.address() as AddressInfo | null)?.port ?? port;
    const readyUrl = `http://127.0.0.1:${boundPort}`;
    console.log(`ITEMFORGE_READY_URL=${readyUrl}`);
    console.log(`[ItemForge Studio] API server listening at ${readyUrl}`);
    console.log(`[ItemForge Studio] Workspace data: ${runtime.dataDir}`);
    console.log(`[ItemForge Studio] Static dist:    ${runtime.distDir}`);
    console.log(`[ItemForge Studio] Bundled DLL:    ${runtime.bundledDllPath}`);
    startParentWatchdog();
  });

  server.on('error', (err: NodeJS.ErrnoException) => {
    if (err.code === 'EADDRINUSE' && allowFallback && port !== 0) {
      console.warn(`[ItemForge Studio] Port ${port} in use, switching to an ephemeral port...`);
      listenWithFallback(0, false);
      return;
    }
    console.error('[ItemForge Studio] Failed to bind local server:', err);
    process.exit(1);
  });
}

async function bootstrap(): Promise<void> {
  // Layer 3/4: 若运行于加密打包态，先校验并解包 resources/payload.ifpkg 至私有运行缓存
  if (runtime.payloadPkgPath) {
    const unpackedDir = await ensureUnpackedBundledPayload(runtime.payloadPkgPath, runtime.dataDir);
    await gameSync.setPayloadOverride(unpackedDir);
  }
  // P1-08: 先完成持久化热更覆盖加载，再对外开放 HTTP 监听，消除首包读到旧载荷的竞态
  await remoteUpdate.restorePersistedModOverride((dir) => gameSync.setPayloadOverride(dir));
  listenWithFallback(Number.isFinite(requestedPort) ? requestedPort : 4788, true);
}

bootstrap().catch((err) => {
  console.error('[ItemForge Studio] Bootstrap failed:', err);
  process.exit(1);
});
