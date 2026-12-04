export type EnhanceCommand = 'grammar' | 'enhance' | 'task';

export class OmniKeyError extends Error {
  statusCode?: number;
  constructor(
    message: string,
    statusCode?: number,
    readonly code?: string,
  ) {
    super(message);
    this.statusCode = statusCode;
  }
}
