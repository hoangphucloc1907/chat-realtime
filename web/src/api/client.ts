import createClient from 'openapi-fetch';
import type { paths } from './generated/contract';

/**
 * The REST API with the paths, parameters and answers of the contract. Used only inside api/, by functions that name
 * the type of their body: openapi-fetch alone accepts a misspelled optional field.
 */
export const api = createClient<paths>({
  // Looked up for every request, so that tests can replace the network.
  fetch: (request) => fetch(request),
});
