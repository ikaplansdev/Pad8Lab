@ SPDX-License-Identifier: GPL-3.0-or-later
@ Switch mode for the Ultimate 2C 2.4 GHz dongle (firmware 1.03): the dongle comes up as a wired controller in the
@ HORI style the Nintendo Switch and Switch 2 accept (0f0d:0092, 8-byte report, no report ID).
@
@ Written in Thumb-1 (unified syntax); build.py assembles it and turns each halfword into TC32 by its top nibble.
@ It replaces 1.03's dead D-input report builder (image 0x74e8-0x76b8, RAM code run at 0x14e8), which only its own
@ sender calls (run 0x173c, while the USB mode is 1). Run addresses below are the RAM copy's: image minus 0x6000.
@
@ switch_report: what the D-input sender calls with the controller's packet; ignores its arguments and reads the
@   packet where the dongle keeps it. Returns what the endpoint send returns (0 busy, 1 sent), as the stock builder did,
@   so the main loop resends a report the endpoint wasn't ready for.
@ switch_link: what the link-up handler (run 0x940) calls instead of init_usb_xinput: USB mode 1, through the same
@   re-enumeration 1.00's D-input setter used; idle while pairing, as init_usb_xinput does.

	.thumb

	.equ	send,		0x1288		@ RAM code: send(data, count, first byte) to EP 0x84; 0 if the endpoint is busy
	.equ	reenum,		0xdc9c		@ flash: 200 ms disconnect, then reconnect with the mode's descriptors
	.equ	init_idle,	0xddf8		@ flash: USB mode 4 (idle)

switch_report:
	push	{r4, r5, r6, r7, lr}
	sub	sp, #8
	ldr	r7, .Lpacket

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

	@ send(report + 1, 7, report[0]): the endpoint gets the 8 bytes with no report ID
	ldrb	r2, [r4, #0]
	adds	r0, r4, #1
	movs	r1, #7
	bl	send
	add	sp, #8
	pop	{r4, r5, r6, r7, pc}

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

switch_link:
	push	{lr}
	ldr	r0, .Lpairing
	ldrb	r0, [r0, #0]
	cmp	r0, #0
	bne	2f
	ldr	r0, .Lusb_mode
	ldrb	r1, [r0, #0]
	cmp	r1, #1
	beq	1f
	movs	r1, #1
	strb	r1, [r0, #0]
	bl	reenum
1:	pop	{pc}
2:	bl	init_idle
	pop	{pc}

	.align	2
.Lpacket:
	.word	0x8430f4		@ the controller's last packet
.Lpairing:
	.word	0x842f14		@ nonzero: the dongle stays idle
.Lusb_mode:
	.word	0x842d41		@ 0 X-input, 1 D-input (here the Switch), 4 idle
.Lhats:
	.word	HATS_FLASH		@ the table below, read at its flash address (build.py fills it in)
hats:
	@ index = up<<3 | down<<2 | left<<1 | right; opposite directions cancel
	.byte	8, 2, 6, 8, 4, 3, 5, 4, 0, 1, 7, 0, 8, 2, 6, 8
