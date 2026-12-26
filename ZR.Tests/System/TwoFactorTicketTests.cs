using System;
using Xunit;
using ZR.Model.System.Dto;
using ZR.ServiceCore.Services;

namespace ZR.Tests;

public class TwoFactorTicketTests
{
	private static TwoFactorTicketPayload NewPayload(long userId = 1L)
	{
		return new TwoFactorTicketPayload
		{
			UserId = userId,
			UserName = "ticket_user",
			NickName = "ticket_user",
			TenantId = "0",
			ClientId = "client-1",
			LoginIP = "127.0.0.1",
			LoginLocation = "本地",
			LoginSource = 1,
			ExpiresAt = DateTime.Now.AddMinutes(5.0)
		};
	}

	private static string NewTicket()
	{
		return Guid.NewGuid().ToString("N");
	}

	[Fact]
	public void ConsumeTwoFactorTicket_同一票据只能消费一次()
	{
		string ticket = NewTicket();
		CacheService.SetTwoFactorTicket(ticket, NewPayload(1L), 5);
		Assert.NotNull(CacheService.ConsumeTwoFactorTicket<TwoFactorTicketPayload>(ticket, 5));
		Assert.Null(CacheService.ConsumeTwoFactorTicket<TwoFactorTicketPayload>(ticket, 5));
	}

	[Fact]
	public void RestoreTwoFactorTicket_归还应撤销消费标记并还原载荷()
	{
		string ticket = NewTicket();
		TwoFactorTicketPayload twoFactorTicketPayload = NewPayload(42L);
		CacheService.SetTwoFactorTicket(ticket, twoFactorTicketPayload, 5);
		TwoFactorTicketPayload twoFactorTicketPayload2 = CacheService.ConsumeTwoFactorTicket<TwoFactorTicketPayload>(ticket, 5);
		Assert.NotNull(twoFactorTicketPayload2);
		CacheService.RestoreTwoFactorTicket(ticket, twoFactorTicketPayload2, twoFactorTicketPayload2.ExpiresAt);
		TwoFactorTicketPayload twoFactorTicketPayload3 = CacheService.ConsumeTwoFactorTicket<TwoFactorTicketPayload>(ticket, 5);
		Assert.NotNull(twoFactorTicketPayload3);
		Assert.Equal(twoFactorTicketPayload.UserId, twoFactorTicketPayload3.UserId);
		Assert.Equal(twoFactorTicketPayload.TenantId, twoFactorTicketPayload3.TenantId);
		Assert.Equal(twoFactorTicketPayload.LoginIP, twoFactorTicketPayload3.LoginIP);
	}

	[Fact]
	public void RestoreTwoFactorTicket_已过绝对过期时间_不应归还()
	{
		string ticket = NewTicket();
		CacheService.SetTwoFactorTicket(ticket, NewPayload(1L), 5);
		TwoFactorTicketPayload twoFactorTicketPayload = CacheService.ConsumeTwoFactorTicket<TwoFactorTicketPayload>(ticket, 5);
		Assert.NotNull(twoFactorTicketPayload);
		CacheService.RestoreTwoFactorTicket(ticket, twoFactorTicketPayload, DateTime.Now.AddMinutes(-1.0));
		Assert.Null(CacheService.ConsumeTwoFactorTicket<TwoFactorTicketPayload>(ticket, 5));
	}

	[Fact]
	public void RestoreTwoFactorTicket_空票据或空载荷_应安全无操作()
	{
		string ticket = NewTicket();
		CacheService.RestoreTwoFactorTicket(null, NewPayload(1L), DateTime.Now.AddMinutes(5.0));
		CacheService.RestoreTwoFactorTicket<TwoFactorTicketPayload>(ticket, null, DateTime.Now.AddMinutes(5.0));
		Assert.Null(CacheService.ConsumeTwoFactorTicket<TwoFactorTicketPayload>(ticket, 5));
	}
}
