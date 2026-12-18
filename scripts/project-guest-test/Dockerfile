# Build with an empty context. Only the VM test image needs these packages.
FROM csweet-alpine-boot-diagnostics:local
RUN apt-get update && apt-get install -y --no-install-recommends bubblewrap binutils
ENTRYPOINT ["/usr/bin/python3","-I","-S","/vm.py"]
