#!/bin/sh

case "$1" in
  "i")
    docker compose up --build
    ;;
  "t")
    docker build --target test .
    ;;
  *)
    echo "i t"
    ;;
esac
