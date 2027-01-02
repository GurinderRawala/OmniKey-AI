import express from 'express';
import request from 'supertest';
import { EventEmitter } from 'events';
import type { Response } from 'express';
import { describe, expect, it, vi } from 'vitest';
import { countCompletedDownload, isCountableDownload } from '../downloadCounting';

const human = { method: 'GET', headers: { 'user-agent': 'Mozilla/5.0 Chrome/159 Safari/537.36' } };

describe('public installer download counting', () => {
  it.each([
    'GPTBot/1',
    'ExaSearchBot/1',
    'Sogou web spider',
    'msh-pdfmin/1',
    'arschiv-ngx',
    'Dataprovider.com',
    'meta-webindexer',
    'HeadlessChrome',
    'virustotalcloud',
    '',
  ])('excludes %s', (ua) => {
    expect(isCountableDownload({ method: 'GET', headers: { 'user-agent': ua } })).toBe(false);
  });
  it.each(['curl/8.7.1', 'OmniKeyAI/1.9.33 Sparkle/2', 'Mozilla/5.0 Chrome/159'])(
    'allows legitimate clients including %s',
    (ua) => {
      expect(isCountableDownload({ method: 'GET', headers: { 'user-agent': ua } })).toBe(true);
    },
  );
  it('excludes HEAD, missing UA and prefetch', () => {
    expect(isCountableDownload({ ...human, method: 'HEAD' })).toBe(false);
    expect(isCountableDownload({ method: 'GET', headers: {} })).toBe(false);
    expect(
      isCountableDownload({
        ...human,
        headers: { ...human.headers, 'sec-purpose': 'prefetch;prerender' },
      }),
    ).toBe(false);
  });
  it('counts only eligible installer redirects and excludes previews and HEAD', async () => {
    const increment = vi.fn().mockResolvedValue(undefined);
    const app = express().get('/windows/installer', (req, res) => {
      countCompletedDownload(req, res, increment, 302);
      res.redirect(302, '/setup.exe');
    });
    await request(app).get('/windows/installer').set(human.headers).expect(302);
    await request(app).head('/windows/installer').set(human.headers).expect(302);
    await request(app)
      .get('/windows/installer')
      .set(human.headers)
      .set('purpose', 'prefetch')
      .expect(302);
    expect(increment).toHaveBeenCalledTimes(1);
  });
  it.each([200, 302, 404, 500])(
    'counts only eligible successful responses (status %s)',
    async (status) => {
      const increment = vi.fn().mockResolvedValue(undefined);
      const app = express();
      app.get('/download', (req, res) => {
        countCompletedDownload(req, res, increment);
        res.status(status).send('fixture');
      });
      await request(app)
        .get('/download')
        .set('User-Agent', human.headers['user-agent'])
        .expect(status);
      await new Promise((resolve) => setImmediate(resolve));
      expect(increment).toHaveBeenCalledTimes(status === 200 ? 1 : 0);
      increment.mockClear();
      await request(app)
        .head('/download')
        .set('User-Agent', human.headers['user-agent'])
        .expect(status);
      await request(app).get('/download').set('User-Agent', 'GPTBot/1').expect(status);
      expect(increment).not.toHaveBeenCalled();
    },
  );
  it.each(['close', 'error'])(
    'does not count an incomplete or failed transfer (%s)',
    async (event) => {
      const res = Object.assign(new EventEmitter(), { statusCode: 200, writableFinished: false });
      const increment = vi.fn().mockResolvedValue(undefined);
      countCompletedDownload(human, res as unknown as Response, increment);
      res.emit(event, new Error('interrupted'));
      res.writableFinished = true;
      res.emit('finish');
      await Promise.resolve();
      expect(increment).not.toHaveBeenCalled();
    },
  );
  it('counts once and tolerates a rejected counter write', async () => {
    const res = Object.assign(new EventEmitter(), { statusCode: 200, writableFinished: true });
    const increment = vi.fn().mockRejectedValue(new Error('unavailable'));
    countCompletedDownload(human, res as unknown as Response, increment);
    res.emit('finish');
    res.emit('finish');
    await new Promise((resolve) => setImmediate(resolve));
    expect(increment).toHaveBeenCalledTimes(1);
  });
  it('does not count when the file stream explicitly cancels counting', async () => {
    const res = Object.assign(new EventEmitter(), { statusCode: 200, writableFinished: true });
    const increment = vi.fn().mockResolvedValue(undefined);
    const cancel = countCompletedDownload(human, res as unknown as Response, increment);
    cancel();
    res.emit('finish');
    await Promise.resolve();
    expect(increment).not.toHaveBeenCalled();
  });
});
