@ SPDX-License-Identifier: GPL-3.0-or-later
@ Switch mode over the cable for the Ultimate 2C Wireless (firmware 1.09): plugged in by USB, the controller comes up
@ as a wired controller in the HORI style the Nintendo Switch and Switch 2 accept (0f0d:0092, 8-byte report, no
@ report ID). Holding the left face button (X) while plugging in gives the stock Xbox mode for that session.
@
@ Written in Thumb-1 (unified syntax); build.py assembles it and turns each halfword into TC32 by its top nibble.
@ It replaces 1.09's D-input report builder (image 0xede8-0xefe4, flash code), which only the D-input sender calls
@ (0xf158, while the USB mode at 0x842e38 is 1). On the Wireless model the stock firmware never picks that mode by
@ cable; the cable's mode chooser (0xf014) calls cable_mode where it would call set_xinput.
@
@ cable_report: what the D-input sender calls with the controller's 20-byte packet by value (r0-r3 = bytes 0-15,
@   bytes 16-19 on the stack). Returns 1 once the report is in endpoint 4, or 0 if the endpoint is still busy, as
@   the stock builder did, so the main loop sends again.
@ cable_mode: D-input (here the Switch) unless the left face button is held at power-on, then the stock X-input.

	.thumb

	.equ	set_xinput,	0xefe4		@ USB mode 0 and re-enumerate, unless it already is
	.equ	set_dinput,	0xeffc		@ USB mode 1 and re-enumerate, unless it already is

cable_report:
	push	{r0, r1, r2, r3}	@ the packet, now contiguous with its bytes 16-19
	push	{r4, r5, r6, r7, lr}
	sub	sp, #8
	add	r7, sp, #28		@ the packet: past the report (8) and r4-r7, lr (20)

	@ the controller's button word, packet bytes 3-6 (unaligned)
	ldrb	r6, [r7, #3]
	ldrb	r0, [r7, #4]
	lsls	r0, r0, #8
	orrs	r6, r0
	ldrb	r0, [r7, #5]
	lsls	r0, r0, #16
	orrs	r6, r0
	ldrb	r0, [r7, #6]
	lsls	r0, r0, #24
	orrs	r6, r0

	@ Switch buttons in r5. Faces by position, as on a Nintendo pad: bottom B, right A, left Y, top X.
	movs	r5, #0
	lsls	r0, r6, #31-12		@ bit 12, right face (B on the 2C)
	bpl	1f
	movs	r0, #0x04		@ A
	orrs	r5, r0
1:	lsls	r0, r6, #31-13		@ bit 13, bottom face (A on the 2C)
	bpl	1f
	movs	r0, #0x02		@ B
	orrs	r5, r0
1:	lsls	r0, r6, #31-4		@ bit 4, left face (X on the 2C)
	bpl	1f
	movs	r0, #0x01		@ Y
	orrs	r5, r0
1:	lsls	r0, r6, #31-5		@ bit 5, top face (Y on the 2C)
	bpl	1f
	movs	r0, #0x08		@ X
	orrs	r5, r0
1:	lsls	r0, r6, #31-10		@ bit 10, LB
	bpl	1f
	movs	r0, #0x10		@ L
	orrs	r5, r0
1:	lsls	r0, r6, #31-11		@ bit 11, RB
	bpl	1f
	movs	r0, #0x20		@ R
	orrs	r5, r0
1:	lsls	r0, r6, #31-14		@ bit 14, a digital left trigger, if the controller sends one
	bpl	1f
	movs	r0, #0x40		@ ZL
	orrs	r5, r0
1:	lsls	r0, r6, #31-15		@ bit 15, a digital right trigger
	bpl	1f
	movs	r0, #0x80		@ ZR
	orrs	r5, r0
1:	lsls	r0, r6, #31-3		@ bit 3, View
	bpl	1f
	movs	r0, #1
	lsls	r0, r0, #8		@ Minus
	orrs	r5, r0
1:	lsls	r0, r6, #31-0		@ bit 0, Menu
	bpl	1f
	movs	r0, #1
	lsls	r0, r0, #9		@ Plus
	orrs	r5, r0
1:	lsls	r0, r6, #31-1		@ bit 1, left stick click
	bpl	1f
	movs	r0, #1
	lsls	r0, r0, #10		@ L stick
	orrs	r5, r0
1:	lsls	r0, r6, #31-2		@ bit 2, right stick click
	bpl	1f
	movs	r0, #1
	lsls	r0, r0, #11		@ R stick
	orrs	r5, r0
1:	lsls	r0, r6, #31-17		@ bit 17, Home
	bpl	1f
	movs	r0, #1
	lsls	r0, r0, #12		@ Home
	orrs	r5, r0
1:	lsls	r0, r6, #31-25		@ bit 25, R4
	bpl	1f
	movs	r0, #1
	lsls	r0, r0, #13		@ Capture
	orrs	r5, r0
1:	lsls	r0, r6, #31-26		@ bit 26, L4
	bpl	1f
	movs	r0, #1
	lsls	r0, r0, #13		@ Capture
	orrs	r5, r0
1:
	@ the analog triggers, packet bytes 15 (left) and 16 (right), pressed from a quarter of their travel
	ldrb	r0, [r7, #15]
	cmp	r0, #0x40
	bcc	1f
	movs	r0, #0x40		@ ZL
	orrs	r5, r0
1:	ldrb	r0, [r7, #16]
	cmp	r0, #0x40
	bcc	1f
	movs	r0, #0x80		@ ZR
	orrs	r5, r0
1:	mov	r4, sp
	strb	r5, [r4, #0]
	lsrs	r5, r5, #8
	strb	r5, [r4, #1]

	@ the hat: up, down, left, right are bits 9, 8, 7, 6; the table gives the Switch's 0-7 clockwise from up, 8 centred
	lsrs	r0, r6, #6
	movs	r1, #15
	ands	r0, r1
	ldr	r1, .Lhats
	ldrb	r0, [r1, r0]
	strb	r0, [r4, #2]

	@ the sticks, 16 bits each from packet byte 7: X falls to the right and Y rises downwards, so X is turned round.
	@ Each becomes 0-255, centre 0x80, rounded: min((v + 0x80) >> 8, 255).
	ldrb	r0, [r7, #7]		@ left X
	ldrb	r1, [r7, #8]
	bl	.Lturned
	strb	r0, [r4, #3]
	ldrb	r0, [r7, #9]		@ left Y
	ldrb	r1, [r7, #10]
	bl	.Lscaled
	strb	r0, [r4, #4]
	ldrb	r0, [r7, #11]		@ right X
	ldrb	r1, [r7, #12]
	bl	.Lturned
	strb	r0, [r4, #5]
	ldrb	r0, [r7, #13]		@ right Y
	ldrb	r1, [r7, #14]
	bl	.Lscaled
	strb	r0, [r4, #6]
	movs	r0, #0			@ the vendor byte
	strb	r0, [r4, #7]

	@ endpoint 4, as the stock builder: busy while its control register's bit 0 is set; else reset its pointer,
	@ fill its FIFO with the 8 bytes (no report ID) and set bit 0 to send them
	ldr	r3, .Lep4_ctrl
	ldrb	r2, [r3, #0]
	movs	r0, #0
	lsls	r2, r2, #31
	bmi	2f
	ldr	r1, .Lep4_ptr
	strb	r0, [r1, #0]
	adds	r1, #8			@ the FIFO, 0x80011c
1:	ldrb	r2, [r4, r0]
	strb	r2, [r1, #0]
	adds	r0, #1
	cmp	r0, #8
	bne	1b
	movs	r0, #1
	strb	r0, [r3, #0]
2:	add	sp, #8
	pop	{r4, r5, r6, r7}
	pop	{r3}
	add	sp, #16			@ the packet's first 16 bytes, pushed above
	bx	r3

@ r0 = low byte, r1 = high byte; returns the axis turned round and scaled
.Lturned:
	lsls	r1, r1, #8
	orrs	r0, r1
	mvns	r0, r0
	lsls	r0, r0, #16
	lsrs	r0, r0, #16
	b	.Lround
@ r0 = low byte, r1 = high byte; returns the axis scaled
.Lscaled:
	lsls	r1, r1, #8
	orrs	r0, r1
.Lround:
	adds	r0, #0x80
	lsrs	r0, r0, #8
	cmp	r0, #0xff
	bls	1f
	movs	r0, #0xff
1:	bx	lr

cable_mode:
	push	{lr}
	ldr	r0, .Lheld
	ldr	r0, [r0, #0]
	lsls	r0, r0, #31-4		@ bit 4, the left face button, held while plugging in
	bmi	1f
	bl	set_dinput
	pop	{pc}
1:	bl	set_xinput
	pop	{pc}

	.align	2
.Lep4_ctrl:
	.word	0x800124		@ endpoint 4's control: bit 0 busy, write 1 to send
.Lep4_ptr:
	.word	0x800114		@ endpoint 4's buffer pointer; its FIFO is 8 bytes on
.Lheld:
	.word	0x84344c		@ the buttons as scanned at power-on, before USB starts
.Lhats:
	.word	HATS_FLASH		@ the table below (build.py fills in its address)
hats:
	@ index = up<<3 | down<<2 | left<<1 | right; opposite directions cancel
	.byte	8, 2, 6, 8, 4, 3, 5, 4, 0, 1, 7, 0, 8, 2, 6, 8
