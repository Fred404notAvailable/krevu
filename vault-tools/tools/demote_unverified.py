import sqlite3
from config import vault_dir  # noqa: E402

conn = sqlite3.connect(str(vault_dir() / "registry.db"))
c = conn.cursor()
c.execute("UPDATE skill_modules SET status = 'candidate' WHERE slug IN ('backend-development', 'svelte')")
conn.commit()
print("Updated candidate count:", c.rowcount)
conn.close()

