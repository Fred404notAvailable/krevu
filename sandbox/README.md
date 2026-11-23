# sandbox

Docker images and scripts for running a generated project's code and tests in
isolation: Dockerfiles per stack, test runners, resource limits and the
network policy.

`check-docker.ps1` (Phase 0) proves the isolation this relies on: no network
when disabled, folder mounts, `docker cp` in and out, memory and time limits,
and which package registries are reachable when the network is on.
