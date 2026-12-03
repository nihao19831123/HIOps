import paramiko
ssh = paramiko.SSHClient()
ssh.set_missing_host_key_policy(paramiko.AutoAddPolicy())
ssh.connect('192.168.114.30', port=22, username='root', password='Admin@123', timeout=5)
sql = 'CREATE INDEX IF NOT EXISTS idx_ah_distinct_fast ON "AgentHeartbeats" ("AgentId", "ReportedAt" DESC);'
stdin, stdout, stderr = ssh.exec_command(f'su - postgres -c \'psql -d hiops -c "{sql}"\'')
print('OUT:', stdout.read().decode('utf-8'))
print('ERR:', stderr.read().decode('utf-8'))

sql2 = 'UPDATE "Incidents" SET "Status" = 2 WHERE "Title" LIKE \'%XXK007%\' AND "Status" = 0;'
stdin, stdout, stderr = ssh.exec_command(f'su - postgres -c \'psql -d hiops -c "{sql2}"\'')
print('OUT2:', stdout.read().decode('utf-8'))
print('ERR2:', stderr.read().decode('utf-8'))

ssh.close()
