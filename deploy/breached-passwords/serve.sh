#!/bin/sh
# Stands in for the range API of Pwned Passwords in the browser tests, so that they need nothing outside of this machine.
# Every password is new to it. The shape of the answer is the real one: 35 characters, a colon and a count. What the
# application does with other answers is tested in the backend (AT_FR002_VerifyEmail.cs).
set -eu
if [ "${1:-}" != answer ]; then
  # The address of this machine only: the container shares its network with the api.
  exec nc -lk -s 127.0.0.1 -p 8090 -e sh "$0" answer
fi

read -r method path _
# The request has to be read to its end, or closing the connection could take the answer with it.
while read -r header && [ "$header" != "$(printf '\r')" ]; do :; done
status='404 Not Found'
body=''
case "$method $path" in
  'GET /range/'?????)
    status='200 OK'
    body='00000000000000000000000000000000000:0'
    ;;
esac
printf 'HTTP/1.1 %s\r\nContent-Type: text/plain\r\nContent-Length: %s\r\nConnection: close\r\n\r\n%s' "$status" "${#body}" "$body"
