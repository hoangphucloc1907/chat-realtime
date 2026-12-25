import createClient from 'openapi-fetch';
import type { paths } from './generated/contract';
import { session } from './session';

/** The REST API for somebody who is signed in: every request carries the access token (ADR-0013). */
export const authorized = createClient<paths>({ fetch: (request) => session.send(request) });
