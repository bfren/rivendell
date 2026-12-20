#!/bin/sh
# Where home's tunnel comes from. Asked of WireGuard each time, because a copy could be out of date (design §5.1)
printf 'Content-Type: text/plain\r\n\r\n'
exec wg show wg-rivendell endpoints
