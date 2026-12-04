# INFRA-REVIEW (IR-03, Q-005): Lightsail alarms.
#
# Not certain that the hashicorp/aws provider has a Lightsail alarm resource, so none is
# declared here (no invented resource types). Verify in the provider docs at review time.
# If it exists, add alarms for: CPU > 80 % for 10 min, status check failed, network out.
#
# Fallback (works today, outside Terraform), once per alarm, by hand or from a script:
#
#   aws lightsail put-alarm --region eu-south-2 \
#     --alarm-name ams-web-cpu-high --metric-name CPUUtilization \
#     --monitored-resource-name ams-web --comparison-operator GreaterThanOrEqualToThreshold \
#     --threshold 80 --evaluation-periods 2 --datapoints-to-alarm 2 \
#     --contact-protocols Email --notification-triggers ALARM --notification-enabled
#
# Lightsail has no memory metric: the API MemoryWatchdog covers it (Q-005).
