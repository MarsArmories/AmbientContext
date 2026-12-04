#!/bin/sh
# Runs one stage of the build exactly as continuous integration does.
#
# Usage: sh eng/ci.sh <stage> [extra dotnet arguments...]
#
#   restore            Restore packages for the solution.
#   format             Fail if any file is not formatted (run after restore).
#   build [args]       Build the solution in Release (run after restore).
#   test [args]        Run all tests with coverage (run after build).
#   pack <dir> [args]  Pack the shipped packages into <dir> (run after build).
#   all                restore, format, build, and test, in that order.
#
# The GitHub and Forgejo workflows both call this script, so that the commands are defined once and the two
# cannot drift apart. It is also the quickest way to reproduce a CI failure locally.
#
# Exits non-zero as soon as a stage fails. Writes build output under artifacts/.
set -eu

solution=AmbientContext.slnx
configuration=Release

if [ "$#" -eq 0 ]; then
    echo "usage: sh eng/ci.sh <restore|format|build|test|pack|all> [arguments]" >&2
    exit 2
fi

stage=$1
shift

case "$stage" in
    restore)
        dotnet restore "$solution" "$@"
        ;;
    format)
        dotnet format "$solution" --verify-no-changes --no-restore "$@"
        ;;
    build)
        dotnet build "$solution" --configuration "$configuration" --no-restore "$@"
        ;;
    test)
        mkdir -p artifacts/test-results
        # Each test process loads the Roslyn compiler and the framework reference set. Two at a time keeps the
        # run inside the memory of a small CI runner; all six at once got one of them killed.
        dotnet test "$solution" --configuration "$configuration" --no-build \
            --max-parallel-test-modules 2 \
            --coverage --coverage-output artifacts/test-results/coverage.cobertura.xml \
            --coverage-output-format cobertura "$@"
        ;;
    pack)
        if [ "$#" -eq 0 ]; then
            echo "usage: sh eng/ci.sh pack <output directory> [arguments]" >&2
            exit 2
        fi

        output=$1
        shift

        for project in AmbientContext.Core AmbientContext.Analyzers; do
            dotnet pack "src/$project/$project.csproj" --configuration "$configuration" --no-build \
                --output "$output" "$@"
        done
        ;;
    all)
        sh "$0" restore
        sh "$0" format
        sh "$0" build
        sh "$0" test
        ;;
    *)
        echo "unknown stage: $stage" >&2
        exit 2
        ;;
esac
