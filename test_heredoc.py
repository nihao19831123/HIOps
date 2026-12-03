import paramiko
ssh = paramiko.SSHClient()
ssh.set_missing_host_key_policy(paramiko.AutoAddPolicy())
ssh.connect('192.168.114.30', port=22, username='root', password='Admin@123', timeout=5)

cmd = '''su - postgres -c "psql -d hiops" << 'EOF'
CREATE INDEX IF NOT EXISTS idx_ah_distinct_fast ON "AgentHeartbeats" ("AgentId", "ReportedAt" DESC);
UPDATE "Incidents" SET "Status" = 2 WHERE "Title" LIKE '%XXK007%' AND "Status" = 0;
EOF
'''
stdin, stdout, stderr = ssh.exec_command(cmd)
print('OUT:\n', stdout.read().decode('utf-8'))
print('ERR:\n', stderr.read().decode('utf-8'))
ssh.close()
