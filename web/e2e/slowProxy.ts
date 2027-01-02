import { request, createServer } from 'node:http';

// For the hard mode `slow`: stands in front of the preview server. Only what a page has asked for comes late: a browser
// says where a request comes from, the requests that a test sends itself do not.

const [port = 0, target = 0] = process.argv.slice(2).map(Number);

createServer((asked, answer) => {
  const isLate = asked.url?.startsWith('/v1/') === true && 'sec-fetch-site' in asked.headers;
  const passedOn = request(
    {
      host: 'localhost',
      port: target,
      method: asked.method,
      path: asked.url,
      headers: asked.headers,
    },
    (given) => {
      const pass = () => {
        answer.writeHead(given.statusCode ?? 502, given.rawHeaders);
        given.pipe(answer);
      };
      if (isLate) setTimeout(pass, 700 + Math.random() * 100);
      else pass();
    },
  );
  // Also when one of both sides has gone.
  passedOn.on('error', () => answer.destroy());
  answer.on('close', () => passedOn.destroy());
  asked.pipe(passedOn);
}).listen(port, 'localhost');
