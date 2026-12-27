#!/bin/sh
# Writes 300 fixed records, some to the error output and some over several lines, then stays alive.
i=0
while [ $i -lt 300 ]; do
  case $((i % 6)) in
    4) echo "{\"level\":\"Warning\",\"message\":\"order $i is slow\",\"service\":\"orders\",\"traceId\":\"$(printf '%032x' $((i / 8)))\"}" ;;
    5) echo "{\"level\":\"Error\",\"message\":\"order $i failed: it's \\\"quoted\\\" 50% off_now [x]\",\"service\":\"payments\"}" >&2 ;;
    *) echo "{\"level\":\"Information\",\"message\":\"order $i processed\",\"service\":\"orders\",\"traceId\":\"$(printf '%032x' $((i / 8)))\"}" ;;
  esac
  i=$((i + 1))
done
exec sleep 86400
