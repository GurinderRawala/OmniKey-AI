import express from 'express';
import request from 'supertest';
import jwt from 'jsonwebtoken';
import { beforeEach, describe, expect, it, vi } from 'vitest';
const mocks = vi.hoisted(() => ({
  findByPk: vi.fn(),
  config: { isSelfHosted: true, blockSaas: false, jwtSecret: 'runtime-test-only-secret' },
}));
vi.mock('../config', () => ({ config: mocks.config }));
vi.mock('../models/subscription', () => ({ Subscription: { findByPk: mocks.findByPk } }));
import { createRuntimeRouter } from '../runtimeRoutes';
import { runtimeMetadata } from '../runtimeMetadata';
function app() {
  const a = express();
  a.use('/api/runtime', createRuntimeRouter());
  return a;
}
const token = (
  claims = { sid: 'local', status: 'active' },
  options: jwt.SignOptions = { expiresIn: 60 },
) => jwt.sign(claims, mocks.config.jwtSecret, options);
beforeEach(() => {
  mocks.config.isSelfHosted = true;
  mocks.config.blockSaas = false;
  mocks.config.jwtSecret = 'runtime-test-only-secret';
  mocks.findByPk
    .mockReset()
    .mockResolvedValue({ subscriptionStatus: 'active', licenseKeyExpiresAt: null });
});
describe('authenticated runtime metadata', () => {
  it.each([true, false])('requires bearer auth even selfHosted=%s', async (selfHosted) => {
    mocks.config.isSelfHosted = selfHosted;
    expect((await request(app()).get('/api/runtime')).status).toBe(401);
    expect(mocks.findByPk).not.toHaveBeenCalled();
  });
  it('reports only startup metadata and disables caching', async () => {
    const result = await request(app())
      .get('/api/runtime')
      .set('Authorization', `Bearer ${token()}`);
    expect(result.status).toBe(200);
    expect(result.headers['cache-control']).toBe('no-store');
    expect(result.body).toEqual(runtimeMetadata);
    expect(Object.keys(result.body).sort()).toEqual([
      'desktopProtocol',
      'packageVersion',
      'schemaVersion',
    ]);
    expect(result.body.desktopProtocol).toEqual({ minimum: 1, maximum: 1 });
  });
  it.each(['Bearer invalid', 'Basic abc', 'Bearer a b'])(
    'rejects malformed/invalid authorization %s',
    async (auth) => {
      expect((await request(app()).get('/api/runtime').set('Authorization', auth)).status).toBe(
        401,
      );
      expect(mocks.findByPk).not.toHaveBeenCalled();
    },
  );
  it('rejects expired tokens and inactive claims', async () => {
    for (const value of [
      token(undefined, { expiresIn: -1 }),
      token({ sid: 'local', status: 'expired' }),
    ])
      expect(
        (await request(app()).get('/api/runtime').set('Authorization', `Bearer ${value}`)).status,
      ).toBe(401);
  });
  it.each([
    null,
    { subscriptionStatus: 'expired' },
    { subscriptionStatus: 'canceled' },
    { subscriptionStatus: 'active', licenseKeyExpiresAt: new Date(0) },
  ])('rejects invalid subscription %j', async (sub) => {
    mocks.findByPk.mockResolvedValue(sub);
    expect(
      (await request(app()).get('/api/runtime').set('Authorization', `Bearer ${token()}`)).status,
    ).toBe(403);
  });
  it('fails closed on database errors without leaking details', async () => {
    mocks.findByPk.mockRejectedValue(new Error('secret database path'));
    const result = await request(app())
      .get('/api/runtime')
      .set('Authorization', `Bearer ${token()}`);
    expect(result.status).toBe(503);
    expect(JSON.stringify(result.body)).not.toContain('secret');
  });
  it('fails closed without signing configuration and when blocked', async () => {
    mocks.config.jwtSecret = '';
    expect((await request(app()).get('/api/runtime')).status).toBe(503);
    mocks.config.blockSaas = true;
    expect((await request(app()).get('/api/runtime')).status).toBe(403);
  });
  it('rejects alternate algorithms, wrong signing key and missing or empty subscription IDs', async () => {
    const values = [
      token(undefined, { algorithm: 'HS512' }),
      jwt.sign({ sid: 'local', status: 'active' }, 'different-test-secret'),
      jwt.sign({ status: 'active' }, mocks.config.jwtSecret),
      token({ sid: '', status: 'active' }),
    ];
    for (const value of values)
      expect(
        (await request(app()).get('/api/runtime').set('Authorization', `Bearer ${value}`)).status,
      ).toBe(401);
    expect(mocks.findByPk).not.toHaveBeenCalled();
  });
});
