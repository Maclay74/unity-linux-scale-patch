UNITY ?= /home/mike/Unity/Hub/Editor/6000.5.0f1/Editor
MANAGED := $(UNITY)/Data/Managed/UnityEngine

CORE := $(MANAGED)/UnityEditor.CoreModule.dll
BACKUP := $(CORE).dnlib-helper-test.orig
PATCHED := build/UnityEditor.CoreModule.patched.dll

HELPER_SRC := PatchHelpers/MainViewFix.cs
HELPER_DLL := PatchHelpers/UnityScaleFix.Helpers.dll

NETSTANDARD := $(UNITY)/Data/MonoBleedingEdge/lib/mono/4.8-api/Facades/netstandard.dll

MCS ?= mcs
DOTNET ?= dotnet

.PHONY: all build-helper build-patcher patch apply restore status clean

all: patch

build-helper:
	$(MCS) \
		-target:library \
		-out:"$(HELPER_DLL)" \
		-r:"$(NETSTANDARD)" \
		-r:"$(MANAGED)/UnityEngine.CoreModule.dll" \
		"$(HELPER_SRC)"

build-patcher:
	$(DOTNET) build -c Release

backup:
	@test -f "$(CORE)" || (echo "Missing Unity DLL: $(CORE)" && exit 1)
	@if [ ! -f "$(BACKUP)" ]; then \
		echo "Creating backup: $(BACKUP)"; \
		cp "$(CORE)" "$(BACKUP)"; \
	else \
		echo "Backup already exists: $(BACKUP)"; \
	fi

patch: build-helper build-patcher backup
	mkdir -p build
	$(DOTNET) run -c Release -- \
		"$(BACKUP)" \
		"$(HELPER_DLL)" \
		"$(PATCHED)"
	@echo "Patched DLL written to: $(PATCHED)"

apply: patch
	cp "$(PATCHED)" "$(CORE)"
	@echo "Applied patched DLL to Unity:"
	@echo "$(CORE)"

restore:
	@test -f "$(BACKUP)" || (echo "No backup found: $(BACKUP)" && exit 1)
	cp "$(BACKUP)" "$(CORE)"
	@echo "Restored original Unity DLL:"
	@echo "$(CORE)"

status:
	@echo "Unity:   $(UNITY)"
	@echo "Core:    $(CORE)"
	@echo "Backup:  $(BACKUP)"
	@if [ -f "$(BACKUP)" ]; then echo "Backup exists"; else echo "Backup missing"; fi
	@echo
	@sha256sum "$(CORE)" 2>/dev/null || true
	@sha256sum "$(BACKUP)" 2>/dev/null || true
	@sha256sum "$(PATCHED)" 2>/dev/null || true

clean:
	rm -rf build
	rm -f "$(HELPER_DLL)"
	$(DOTNET) clean -c Release || true