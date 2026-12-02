# Única entrada pública (TFC-02/03): HTTP 80 de var.allowed_cidrs (security_groups.tf) para o Host na 8080.
resource "aws_lb" "this" {
  name               = local.name
  internal           = false
  load_balancer_type = "application"
  security_groups    = [aws_security_group.this["alb"].id]
  subnets            = [for s in aws_subnet.public : s.id]
}

resource "aws_lb_target_group" "host" {
  name                 = "${local.name}-host"
  port                 = 8080
  protocol             = "HTTP"
  target_type          = "ip"
  vpc_id               = aws_vpc.this.id
  deregistration_delay = 30

  health_check {
    path     = "/health"
    matcher  = "200"
    interval = 15
  }
}

resource "aws_lb_listener" "http" {
  load_balancer_arn = aws_lb.this.arn
  port              = 80
  protocol          = "HTTP"

  default_action {
    type             = "forward"
    target_group_arn = aws_lb_target_group.host.arn
  }
}
