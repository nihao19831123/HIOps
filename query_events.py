import paramiko
ssh = paramiko.SSHClient()
ssh.set_missing_host_key_policy(paramiko.AutoAddPolicy())
ssh.connect('192.168.114.30', port=22, username='root', password='Admin@123', timeout=5)

cmd = '''su - postgres -c "psql -d hiops -t -A" << 'EOF'
SELECT "Description" FROM "NormalizedEvents" WHERE "Id" = 'a6274a88-5b7f-4f6c-90b4-7f08c2efb95d';
EOF
'''
stdin, stdout, stderr = ssh.exec_command(cmd)
print('DESC:\n', stdout.read().decode('utf-8'))
ssh.close()
