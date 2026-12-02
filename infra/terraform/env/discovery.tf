# DNS privado da VPC: as tasks se acham por <serviço>.gateway.local (Cloud Map), sem load balancer interno.
resource "aws_service_discovery_private_dns_namespace" "this" {
  name        = "gateway.local"
  description = "Descoberta interna do gateway ${var.environment}."
  vpc         = aws_vpc.this.id
}

resource "aws_service_discovery_service" "this" {
  for_each = toset(local.discoverable_services)

  name = each.key

  dns_config {
    namespace_id   = aws_service_discovery_private_dns_namespace.this.id
    routing_policy = "MULTIVALUE"

    dns_records {
      ttl  = 10
      type = "A"
    }
  }
}

locals {
  discoverable_services = ["kafka", "redis", "simulator"]
  namespace             = aws_service_discovery_private_dns_namespace.this.name
}
