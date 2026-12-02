# 17 — Local Integration Guide (WSL)

Run these on the WSL host. The cloud workspace cannot run .NET (BL-01) or the live stack (BL-02).

## 1. Restore branches from the V3 bundles
```bash
git clone BuildMind-V3-backend.bundle -b feature/regulation-driven-architectural-v3 BuildMind-V3-backend
git clone BuildMind-V3-frontend.bundle -b feature/regulation-driven-architectural-v3-ui BuildMind-V3-frontend
```
Or fetch into the existing clones: `git fetch <bundle> feature/regulation-driven-architectural-v3:feature/regulation-driven-architectural-v3`.

## 2. Python (as the non-root `buildmind` user)
```bash
cd python-services && python -m pytest -q          # expect all pass incl. OCR sandbox (non-root)
python -m pytest -q tests/v3 -v                     # V3 rule, applicability and envelope tests
cd ../rag-service && python -m pytest -q
```

## 3. .NET (Gate A for C#; record actual counts in 20-final-verification-report.md)
```bash
dotnet restore BuildMind.sln
dotnet build BuildMind.sln -c Debug && dotnet build BuildMind.sln -c Release
dotnet test BuildMind.sln --logger "trx;LogFileName=v3-baseline.trx"
```
Through B2 no C# has changed. These runs re-establish the .NET baseline (historical 5,220) for V3.

## 4. Frontend
```bash
npm ci && npm run verify
npx playwright test          # mock build; live specs need the API env vars
```

## 5. Rollback
Every V3 change is additive on the V3 branches. Check out `a192409` / `4b29f0c` to roll back. No migrations exist yet.
