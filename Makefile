.PHONY: build test git-check audit
build:
	python3 tools/build.py
# The C# tests run the built runner (make build first).
test:
	python3 tests/flat_image_test.py
	python3 tests/yuv_planes_test.py
	python3 tests/hdr_auto_test.py
	python3 tests/hdr_lut_test.py
	python3 tests/hdr_separated_test.py
git-check:
	python3 sdk/tools/git_guard.py --staged
audit:
	python3 sdk/tools/security_audit.py
