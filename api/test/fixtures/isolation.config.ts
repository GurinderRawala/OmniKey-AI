import path from 'path';
import base from '../../vitest.config';

export default {
  ...base,
  test: {
    ...base.test,
    include: [path.resolve(__dirname, 'databaseIsolation.fixture.ts').split(path.sep).join('/')],
  },
};
