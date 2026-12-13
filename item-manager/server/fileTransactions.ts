import fs from 'node:fs/promises';
import path from 'node:path';
import { createHash } from 'node:crypto';

export class OperationConflictError extends Error {}
export class InvalidOperationError extends Error {}
export class MissingResourceError extends Error {}

export interface AtomicWriter {
  atomicWriteFile(target: string, content: string | Buffer): Promise<number>;
}

export async function readOptionalFile(target: string): Promise<Buffer | null> {
  try {
    return await fs.readFile(target);
  } catch (error) {
    if ((error as NodeJS.ErrnoException).code === 'ENOENT') return null;
    throw error;
  }
}

export async function removeOptionalFile(target: string): Promise<void> {
  try {
    await fs.unlink(target);
  } catch (error) {
    if ((error as NodeJS.ErrnoException).code !== 'ENOENT') throw error;
  }
}

export async function assertManagedPath(root: string, target: string): Promise<void> {
  const relative = path.relative(path.resolve(root), path.resolve(target));
  if (!relative || relative.startsWith(`..${path.sep}`) || relative === '..' || path.isAbsolute(relative)) {
    throw new InvalidOperationError(`受管路径越界：${target}`);
  }
  let current = path.resolve(root);
  for (const segment of relative.split(path.sep)) {
    current = path.join(current, segment);
    try {
      const stat = await fs.lstat(current);
      if (stat.isSymbolicLink()) throw new InvalidOperationError(`受管路径不能包含重解析链接：${current}`);
    } catch (error) {
      if ((error as NodeJS.ErrnoException).code !== 'ENOENT') throw error;
    }
  }
}

function isProcessAlive(pid: number): boolean {
  if (!Number.isInteger(pid) || pid <= 0) return false;
  try {
    process.kill(pid, 0);
    return true;
  } catch (err: unknown) {
    return (err as NodeJS.ErrnoException)?.code === 'EPERM';
  }
}

async function tryCleanStaleLock(lockPath: string): Promise<boolean> {
  try {
    const raw = await fs.readFile(lockPath, 'utf8');
    const trimmed = raw.trim();
    if (!trimmed) {
      const st = await fs.stat(lockPath);
      // 仅当空锁文件遗留超过 30 秒才判定为崩溃残留，防止误删正在写入中的新锁
      if (Date.now() - st.mtimeMs < 30_000) return false;
      await fs.unlink(lockPath);
      return true;
    }
    const parsed = JSON.parse(trimmed) as { pid?: unknown; startedAt?: unknown };
    const pid = typeof parsed.pid === 'number' ? parsed.pid : -1;
    if (pid > 0 && isProcessAlive(pid)) {
      return false;
    }
    await fs.unlink(lockPath);
    console.warn(`[ItemForge] 已自动回收已退出进程 (pid=${pid}) 遗留的陈旧锁文件：${lockPath}`);
    return true;
  } catch (err: unknown) {
    const code = (err as NodeJS.ErrnoException)?.code;
    if (code === 'ENOENT') return true;
    // 损坏锁文件且已存在超过 30 秒，安全回收
    try {
      const st = await fs.stat(lockPath);
      if (Date.now() - st.mtimeMs >= 30_000) {
        await fs.unlink(lockPath);
        return true;
      }
    } catch {
      // Ignore secondary stat/unlink error
    }
    return false;
  }
}

export async function withDirectoryLock<T>(root: string, name: string, action: () => Promise<T>): Promise<T> {
  await fs.mkdir(root, { recursive: true });
  // A lock in the actual directory coordinates aliases, junctions and separate processes.
  const lockPath = path.join(await fs.realpath(root), name);
  let handle;
  for (let attempt = 0; attempt < 2; attempt++) {
    try {
      handle = await fs.open(lockPath, 'wx');
      break;
    } catch (error) {
      if ((error as NodeJS.ErrnoException).code === 'EEXIST') {
        if (attempt === 0 && (await tryCleanStaleLock(lockPath))) {
          continue;
        }
        throw new OperationConflictError(`目录正由另一项操作占用；确认没有运行中的操作后再处理锁文件：${lockPath}`);
      }
      throw error;
    }
  }
  if (!handle) {
    throw new OperationConflictError(`目录正由另一项操作占用；确认没有运行中的操作后再处理锁文件：${lockPath}`);
  }
  let failure: unknown;
  try {
    await handle.writeFile(JSON.stringify({ pid: process.pid, startedAt: new Date().toISOString() }));
    return await action();
  } catch (error) {
    failure = error;
    throw error;
  } finally {
    const cleanupErrors: unknown[] = [];
    try { await handle.close(); } catch (error) { cleanupErrors.push(error); }
    try { await fs.unlink(lockPath); } catch (error) { cleanupErrors.push(error); }
    if (cleanupErrors.length) throw new AggregateError(failure ? [failure, ...cleanupErrors] : cleanupErrors, '目录锁清理失败');
  }
}

export interface FileChange { target: string; content: string | Buffer | null }

/** Write-ahead recovery record: failures restore every touched file, including absence. */
export async function commitFileChanges(writer: AtomicWriter, root: string, changes: FileChange[], journalName: string): Promise<void> {
  const journal = path.join(root, journalName);
  if (await readOptionalFile(journal)) {
    throw new OperationConflictError(`存在未完成事务，须按恢复记录处理后重试：${journal}`);
  }
  const targets = new Set<string>();
  const states = [];
  for (const change of changes) {
    await assertManagedPath(root, change.target);
    if (targets.has(change.target)) throw new InvalidOperationError(`事务路径重复：${change.target}`);
    targets.add(change.target);
    const prior = await readOptionalFile(change.target);
    states.push({ ...change, prior });
  }
  await writer.atomicWriteFile(journal, JSON.stringify({
    format: 1,
    createdAt: new Date().toISOString(),
    files: states.map(({ target, prior }) => ({ path: path.relative(root, target), previousBase64: prior?.toString('base64') ?? null })),
  }, null, 2));
  const touched = [];
  try {
    for (const state of states) {
      touched.push(state);
      if (state.content === null) await removeOptionalFile(state.target);
      else await writer.atomicWriteFile(state.target, state.content);
      const actual = await readOptionalFile(state.target);
      const expected = state.content === null ? null : Buffer.from(state.content);
      if (actual === null ? expected !== null : expected === null || !actual.equals(expected)) {
        throw new Error(`事务写入回读不一致：${state.target}`);
      }
    }
  } catch (error) {
    const failures: unknown[] = [];
    for (const state of touched.reverse()) {
      try {
        if (state.prior === null) await removeOptionalFile(state.target);
        else await writer.atomicWriteFile(state.target, state.prior);
        const restored = await readOptionalFile(state.target);
        if (restored === null ? state.prior !== null : state.prior === null || !restored.equals(state.prior)) {
          throw new Error(`事务补偿回读不一致：${state.target}`);
        }
      } catch (restoreError) { failures.push(restoreError); }
    }
    if (failures.length) throw new AggregateError([error, ...failures], `事务失败且补偿不完整，恢复记录已保留：${journal}`);
    await removeOptionalFile(journal);
    throw error;
  }
  await removeOptionalFile(journal);
}

export function sha256(content: Buffer): string {
  return createHash('sha256').update(content).digest('hex');
}
