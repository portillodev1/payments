output "alb_url" {
  description = "URL pública da API (TFC-09)."
  value       = "http://${aws_lb.this.dns_name}"
}
