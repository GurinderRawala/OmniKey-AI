import express from 'express';
import jwt from 'jsonwebtoken';
import { config } from './config';
import { Subscription } from './models/subscription';
import { runtimeMetadata } from './runtimeMetadata';

// Deliberately does not use the legacy self-hosted auth bypass. Metadata is
// read-only and contains no filesystem paths, machine IDs or credentials.
export function createRuntimeRouter(): express.Router {
  const router = express.Router();
  router.use((_req, res, next) => {
    res.set('Cache-Control', 'no-store');
    next();
  });
  router.get('/', async (req, res) => {
    if (config.blockSaas) {
      res.status(403).json({ error: 'Access is blocked.' });
      return;
    }
    if (!config.jwtSecret) {
      res.status(503).json({ error: 'Runtime authentication unavailable.' });
      return;
    }
    const match = /^Bearer ([^\s]+)$/.exec(req.headers.authorization ?? '');
    if (!match) {
      res.status(401).json({ error: 'A subscription bearer token is required.' });
      return;
    }
    let sid: string;
    try {
      const payload = jwt.verify(match[1], config.jwtSecret, { algorithms: ['HS256'] });
      if (
        typeof payload !== 'object' ||
        typeof payload.sid !== 'string' ||
        !payload.sid ||
        payload.status !== 'active'
      )
        throw new Error('Invalid claims');
      sid = payload.sid;
    } catch {
      res.status(401).json({ error: 'Invalid or expired subscription token.' });
      return;
    }
    try {
      const subscription = await Subscription.findByPk(sid);
      if (
        !subscription ||
        subscription.subscriptionStatus === 'expired' ||
        subscription.subscriptionStatus === 'canceled' ||
        (subscription.licenseKeyExpiresAt && subscription.licenseKeyExpiresAt <= new Date())
      ) {
        res.status(403).json({ error: 'Subscription is not active.' });
        return;
      }
      res.json(runtimeMetadata);
    } catch {
      res.status(503).json({ error: 'Runtime metadata temporarily unavailable.' });
    }
  });
  return router;
}
