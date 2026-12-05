# PyPI upstream fixtures

Recorded from pypi.org's Simple Repository API on 2026-12-03 (`Accept: application/vnd.pypi.simple.v1+json`,
API version 1.4), so provider tests never touch the network.

| File | Recorded from |
| --- | --- |
| `six.json` | `GET /simple/six/`, trimmed to 1.4.1 (an sdist only), 1.9.0, 1.16.0 and 1.17.0 (an sdist and a wheel each) |
| `requests.json` | `GET /simple/requests/`, trimmed to 2.31.0, 2.32.0 (yanked: "Yanked due to conflicts with CVE-2024-35195 mitigation") and 2.32.3 |
| `six-1.17.0-py2.py3-none-any.whl` | `GET https://files.pythonhosted.org/packages/b7/ce/.../six-1.17.0-py2.py3-none-any.whl` (sha256 `4721f391...3274`) |
| `requirements.txt` | Hand-written in `pip-compile --generate-hashes` shape with the recorded hashes: two pinned projects, a transitive one, an editable install and a URL dependency |
| `six-1.16.0.tar.gz`, `six-1.17.0.tar.gz` | The two sdists from files.pythonhosted.org (sha256 `1e61c374...c926` and `ff70335d...2a81`), recorded 2026-12-05 for comparing versions |
