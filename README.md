# Finance-&-budget-for-city-management
this is a group project for software adv dev, we are suppose to do unit feature for finance and budget for city management. 

## Running the page against the live Azure API (BF-31)

The website can run against our real API on Azure (real database and real HR data) instead of a local API.

### Against a local API (default)

```bash
dotnet run --project Finance.Api
cd frontend
npm install
npm run dev
```

### Against the live Azure API

```bash
cd frontend
npm install
npm run dev:live
```

Then open http://localhost:5173 and log in.

- The live API address is stored in `frontend/.env.live` (`VITE_API_TARGET`). If the API link changes, edit only that file.
- To point at any other API once, run: `VITE_API_TARGET=https://your-api-address npm run dev`
- Login goes through Registration's login service. Use the test accounts `financemanager` (Manager) and `financeuser` (User). Ask the team for the test password; it is not stored in this repo.
- Azure can be slow on the first request after it has been idle. Wait a few seconds and refresh.